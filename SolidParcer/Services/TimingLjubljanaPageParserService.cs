using OpenQA.Selenium;
using OpenQA.Selenium.Support.UI;
using SolidParcer.Interfaces;
using SolidParcer.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace SolidParcer.Services
{
    public class TimingLjubljanaPageParserService : IPageParserService
    {
        private const string TableSelector = "#MainContent_GridView1";
        private const string SidebarLinkSelector = "#MainContent_DivKategorijeRez a[href*='disc=']";
        private readonly IPaginationHandler _paginationHandler;

        // ★ Все SKUPNO-коды, которые должны быть в списке для «нормального» ивента
        private static readonly string[] KnownSkupnoCodes = { "1M", "1Z", "2M", "2Z" };

        public TimingLjubljanaPageParserService(IPaginationHandler paginationHandler)
        {
            _paginationHandler = paginationHandler;
        }

        public string ExtractEventTitle(IWebDriver driver)
        {
            try
            {
                var h1 = driver.FindElements(By.CssSelector("#MainContent_divRezultatiDesni h1")).FirstOrDefault();
                if (h1 != null && !string.IsNullOrWhiteSpace(h1.Text))
                    return h1.Text.Trim();
            }
            catch { }
            return null;
        }

        public string ExtractEventDate(IWebDriver driver)
        {
            try
            {
                foreach (var p in driver.FindElements(By.CssSelector("#MainContent_divRezultatiDesni p")))
                {
                    try
                    {
                        var m = Regex.Match(p.Text, @"(\d{1,2})\.\s*(\d{1,2})\.\s*(\d{4})");
                        if (m.Success)
                            return $"{m.Groups[1].Value.PadLeft(2, '0')}.{m.Groups[2].Value.PadLeft(2, '0')}.{m.Groups[3].Value}";
                    }
                    catch (StaleElementReferenceException) { }
                }
            }
            catch { }
            return null;
        }

        // ---------------------------------------------------------------
        //  Форматы
        // ---------------------------------------------------------------

        public List<string> GetAvailableFormats(IWebDriver driver)
        {
            // ★ Ждём, пока сайдбар реально прогрузится (хотя бы 1 ссылка)
            try
            {
                new WebDriverWait(driver, TimeSpan.FromSeconds(15))
                    .Until(d => d.FindElements(By.CssSelector(SidebarLinkSelector)).Count > 0);
            }
            catch (WebDriverTimeoutException)
            {
                Console.WriteLine("  ★ Сайдбар не появился за 15с");
            }

            // ★ Даже если ссылки есть, могли прогрузиться не все.
            //   Даём браузеру 500мс дорисовать.
            System.Threading.Thread.Sleep(500);

            var formats = new List<string>();
            var allCodes = new List<string>();

            try
            {
                foreach (var link in driver.FindElements(By.CssSelector(SidebarLinkSelector)))
                {
                    try
                    {
                        string href = link.GetAttribute("href") ?? "";
                        var m = Regex.Match(href, @"disc=([^&]+)");
                        if (!m.Success) continue;
                        string code = m.Groups[1].Value;
                        allCodes.Add(code);

                        // Только SKUPNO (1M, 1Z, 2M, 2Z), подкатегории (1MA, 2MB и т.д.) — срезы
                        if (!Regex.IsMatch(code, @"^[12][MZ]$")) continue;

                        if (!formats.Contains(code)) formats.Add(code);
                    }
                    catch (StaleElementReferenceException) { }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"  Ошибка чтения сайдбара: {ex.Message}");
            }

            Console.WriteLine($"  Все disc-коды в сайдбаре: {string.Join(", ", allCodes.Distinct())}");
            Console.WriteLine($"  Отфильтровано SKUPNO: {string.Join(", ", formats)}");
            return formats;
        }

        // ---------------------------------------------------------------
        //  Парсинг одного формата
        // ---------------------------------------------------------------

        public List<ParticipantRecord> ParseFormat(IWebDriver driver, string format)
        {
            string targetUrl = BuildUrl(driver.Url, format);

            if (driver.Url != targetUrl)
            {
                driver.Navigate().GoToUrl(targetUrl);
                HideCookieBanner(driver);

                // ★ Быстрая проверка: сайт не редиректнул на другой disc?
                try
                {
                    new WebDriverWait(driver, TimeSpan.FromSeconds(10))
                        .Until(d => Regex.IsMatch(d.Url, @"disc=", RegexOptions.IgnoreCase));
                }
                catch { }

                var discMatch = Regex.Match(driver.Url, @"disc=([^&]+)", RegexOptions.IgnoreCase);
                if (discMatch.Success && !discMatch.Groups[1].Value.Equals(format, StringComparison.OrdinalIgnoreCase))
                {
                    Console.WriteLine($"  ★ Формат {format} не существует (URL редиректнул на disc={discMatch.Groups[1].Value})");
                    return new List<ParticipantRecord>();
                }

                try
                {
                    new WebDriverWait(driver, TimeSpan.FromSeconds(45))
                        .Until(d =>
                        {
                            try
                            {
                                var table = d.FindElements(By.CssSelector(TableSelector)).FirstOrDefault();
                                if (table == null) return false;
                                var rows = table.FindElements(By.CssSelector("tbody tr"));
                                int dataRows = rows.Count(r =>
                                {
                                    try
                                    {
                                        var c = r.FindElements(By.CssSelector("td"));
                                        return c.Count >= 3 && c[0].GetAttribute("colspan") == null;
                                    }
                                    catch { return false; }
                                });
                                return dataRows >= 3;
                            }
                            catch { return false; }
                        });
                }
                catch (WebDriverTimeoutException)
                {
                    Console.WriteLine($"  Таблица не появилась для {format}");
                    return new List<ParticipantRecord>();
                }
            }

            string gender = format.EndsWith("M", StringComparison.OrdinalIgnoreCase) ? "М"
                          : format.EndsWith("Z", StringComparison.OrdinalIgnoreCase) ? "Ж" : "";

            var records = _paginationHandler.CollectRowsWithPagination(driver);
            foreach (var r in records)
            {
                r.Format = format;
                r.Gender = gender;
            }
            return records;
        }

        // ---------------------------------------------------------------
        //  Сбор всех записей
        // ---------------------------------------------------------------

        public List<ParticipantRecord> CollectAllRecords(IWebDriver driver)
        {
            var allRecords = new List<ParticipantRecord>();
            var formatsFromSidebar = GetAvailableFormats(driver);

            // ★ Принудительно добавляем недостающие SKUPNO-коды
            var formatsToTry = new List<string>(formatsFromSidebar);
            foreach (var code in KnownSkupnoCodes)
            {
                if (!formatsToTry.Any(f => f.Equals(code, StringComparison.OrdinalIgnoreCase)))
                {
                    Console.WriteLine($"  ★ Добавляем недостающий формат: {code}");
                    formatsToTry.Add(code);
                }
            }

            Console.WriteLine($"\nИтого форматов к парсингу ({formatsToTry.Count}): {string.Join(", ", formatsToTry)}");

            string originalUrl = driver.Url;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var format in formatsToTry)
            {
                if (!seen.Add(format)) continue;

                Console.WriteLine($"\nПарсим: {format}");
                try
                {
                    var recs = ParseFormat(driver, format);
                    Console.WriteLine($"  Записей: {recs.Count}");
                    if (recs.Count > 0)
                        allRecords.AddRange(recs);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"  Ошибка: {ex.Message}");
                }
            }

            try { driver.Navigate().GoToUrl(originalUrl); } catch { }
            return allRecords;
        }

        public Dictionary<string, string> GetRaceNames(IWebDriver driver)
        {
            var dict = new Dictionary<string, string>();
            try
            {
                foreach (var row in driver.FindElements(By.CssSelector("#MainContent_DivKategorijeRez .filters table tr")))
                {
                    try
                    {
                        var link = row.FindElements(By.CssSelector("a[href*='disc=']")).FirstOrDefault();
                        if (link == null) continue;
                        var m = Regex.Match(link.GetAttribute("href") ?? "", @"disc=([^&]+)");
                        if (!m.Success) continue;
                        string code = m.Groups[1].Value;
                        if (!Regex.IsMatch(code, @"^[12][MZ]$")) continue;

                        var cells = row.FindElements(By.CssSelector("td"));
                        dict[code] = cells.Count > 1 ? cells[1].Text.Trim() : code;
                    }
                    catch (StaleElementReferenceException) { }
                }
            }
            catch { }
            return dict;
        }

        // ---------------------------------------------------------------
        //  Утилиты
        // ---------------------------------------------------------------

        private string BuildUrl(string url, string disc)
        {
            int q = url.IndexOf('?');
            string baseUrl = q >= 0 ? url.Substring(0, q) : url;
            string query = q >= 0 ? url.Substring(q + 1) : "";

            int h = query.IndexOf('#');
            if (h >= 0) query = query.Substring(0, h);

            var parts = query.Split('&', StringSplitOptions.RemoveEmptyEntries).ToList();
            var list = new List<string>();
            bool replaced = false;
            foreach (var p in parts)
            {
                if (p.StartsWith("disc=", StringComparison.OrdinalIgnoreCase))
                {
                    list.Add($"disc={disc}");
                    replaced = true;
                }
                else list.Add(p);
            }
            if (!replaced) list.Add($"disc={disc}");
            return baseUrl + "?" + string.Join("&", list);
        }

        private void HideCookieBanner(IWebDriver driver)
        {
            try
            {
                ((IJavaScriptExecutor)driver).ExecuteScript(
                    "var b = document.getElementById('bannerPiskotek'); if (b) b.style.display = 'none';");
            }
            catch { }
        }
    }
}
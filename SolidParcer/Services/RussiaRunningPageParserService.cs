using OpenQA.Selenium;
using OpenQA.Selenium.Support.UI;
using SolidParcer.Interfaces;
using SolidParcer.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Text;

namespace SolidParcer.Services
{
    public class RussiaRunningPageParserService : IPageParserService
    {
        private const string TableRowSelector = "div.results-table.individual > div.results-body.results-row";
        private const string PaginationSelector = ".list-paging";

        // ★ Пропускаем всё, кроме «Велогонка <N> Лье»
        private static readonly Regex TargetRaceRegex =
            new Regex(@"Велогонк[аи]\s+\d+\s+Лье", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public string ExtractEventTitle(IWebDriver driver)
        {
            try
            {
                var js = (IJavaScriptExecutor)driver;
                string name = js.ExecuteScript("return (window.config && window.config.eventName) || null;")?.ToString();
                if (!string.IsNullOrWhiteSpace(name)) return name.Trim();
            }
            catch { }

            try
            {
                var el = driver.FindElements(By.CssSelector(".event-info .event-name")).FirstOrDefault();
                if (el != null && !string.IsNullOrWhiteSpace(el.Text))
                    return el.Text.Trim();
            }
            catch { }
            return null;
        }

        public string ExtractEventDate(IWebDriver driver)
        {
            try
            {
                var info = driver.FindElements(By.CssSelector(".event-info p")).FirstOrDefault();
                if (info != null)
                {
                    var m = Regex.Match(info.Text, @"(\d{1,2})\s+([А-Яа-яЁёA-Za-z]+)\s+(\d{4})");
                    if (m.Success)
                    {
                        string[] ruMonths = { "января","февраля","марта","апреля","мая","июня",
                                              "июля","августа","сентября","октября","ноября","декабря" };
                        string[] enMonths = { "january","february","march","april","may","june",
                                              "july","august","september","october","november","december" };
                        string monName = m.Groups[2].Value.ToLowerInvariant();
                        int idx = Array.IndexOf(ruMonths, monName);
                        if (idx < 0) idx = Array.IndexOf(enMonths, monName);
                        if (idx >= 0)
                            return $"{m.Groups[1].Value.PadLeft(2, '0')}.{(idx + 1):D2}.{m.Groups[3].Value}";
                    }
                }
            }
            catch { }
            return null;
        }

        public List<string> GetAvailableFormats(IWebDriver driver)
        {
            var formats = new List<string>();
            try
            {
                var js = (IJavaScriptExecutor)driver;
                string json = js.ExecuteScript("return JSON.stringify((window.config && window.config.races) || []);")?.ToString();
                if (!string.IsNullOrEmpty(json))
                {
                    var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
                    var races = JsonSerializer.Deserialize<List<RaceInfo>>(json, options);
                    if (races != null)
                    {
                        foreach (var r in races)
                        {
                            if (string.IsNullOrEmpty(r.id) || string.IsNullOrEmpty(r.title)) continue;
                            if (TargetRaceRegex.IsMatch(r.title))
                                formats.Add(r.id);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"  Ошибка при получении форматов: {ex.Message}");
            }
            return formats;
        }

        public List<ParticipantRecord> ParseFormat(IWebDriver driver, string format)
        {
            string targetUrl = BuildUrl(driver.Url, format);
            if (driver.Url != targetUrl)
            {
                driver.Navigate().GoToUrl(targetUrl);
                if (!WaitForResults(driver))
                {
                    Console.WriteLine($"  Не удалось загрузить таблицу для {format}");
                    return new List<ParticipantRecord>();
                }
            }

            var records = new List<ParticipantRecord>();
            int page = 1;
            const int maxPages = 200;
            string prevSig = null;

            while (page <= maxPages)
            {
                Console.WriteLine($"    Страница {page}...");
                var pageRecords = ParseCurrentPage(driver);
                Console.WriteLine($"      Записей: {pageRecords.Count}");
                records.AddRange(pageRecords);

                // Маркер: не зациклились ли на одной странице
                string sig = GetFirstRowSignature(driver);
                if (sig != null && sig == prevSig)
                {
                    Console.WriteLine("      Первая строка не изменилась — завершаем.");
                    break;
                }
                prevSig = sig;

                if (!TryGoToNextPage(driver, page)) break;
                page++;
            }

            foreach (var r in records) r.Format = format;
            return records;
        }

        public List<ParticipantRecord> CollectAllRecords(IWebDriver driver)
        {
            var all = new List<ParticipantRecord>();
            var formats = GetAvailableFormats(driver);
            Console.WriteLine($"Найдено велогоночных заездов (10/1 Лье): {formats.Count}");

            string originalUrl = driver.Url;

            foreach (var format in formats)
            {
                Console.WriteLine($"\nПарсим заезд {format}");
                try
                {
                    var recs = ParseFormat(driver, format);
                    Console.WriteLine($"  Итого записей: {recs.Count}");
                    all.AddRange(recs);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"  Ошибка: {ex.Message}");
                }
            }

            try { driver.Navigate().GoToUrl(originalUrl); } catch { }
            return all;
        }

        public Dictionary<string, string> GetRaceNames(IWebDriver driver)
        {
            var dict = new Dictionary<string, string>();
            try
            {
                var js = (IJavaScriptExecutor)driver;
                string json = js.ExecuteScript("return JSON.stringify((window.config && window.config.races) || []);")?.ToString();
                if (!string.IsNullOrEmpty(json))
                {
                    var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
                    var races = JsonSerializer.Deserialize<List<RaceInfo>>(json, options);
                    if (races != null)
                        foreach (var r in races)
                            if (!string.IsNullOrEmpty(r.id) && !string.IsNullOrEmpty(r.title))
                                dict[r.id] = r.title;
                }
            }
            catch { }
            return dict;
        }

        // ---------- helpers ----------

        private bool WaitForResults(IWebDriver driver)
        {
            try
            {
                var wait = new WebDriverWait(driver, TimeSpan.FromSeconds(30));
                wait.Until(d =>
                {
                    try
                    {
                        var rows = d.FindElements(By.CssSelector(TableRowSelector));
                        return rows.Any(r => r.FindElements(By.CssSelector(".results-col.position")).Count > 0);
                    }
                    catch { return false; }
                });
                System.Threading.Thread.Sleep(1000);
                return true;
            }
            catch (WebDriverTimeoutException)
            {
                return false;
            }
        }

        private List<ParticipantRecord> ParseCurrentPage(IWebDriver driver)
        {
            var records = new List<ParticipantRecord>();
            try
            {
                var rows = driver.FindElements(By.CssSelector(TableRowSelector));
                foreach (var row in rows)
                {
                    try
                    {
                        var rec = ParseRow(row);
                        if (rec != null) records.Add(rec);
                    }
                    catch (StaleElementReferenceException) { }
                    catch (Exception ex) { Console.WriteLine($"      Строка пропущена: {ex.Message}"); }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"    Ошибка парсинга страницы: {ex.Message}");
            }
            return records;
        }

        private ParticipantRecord ParseRow(IWebElement row)
        {
            string bib = SafeText(row, ".results-col.bibnumber .wrapper span");
            string name = SafeText(row, ".results-col.participant .participant-main-info a");
            if (string.IsNullOrEmpty(name))
                name = SafeText(row, ".results-col.participant .participant-main-info span");
            string club = SafeText(row, ".results-col.raceclub .wrapper span");
            string catFull = SafeText(row, ".results-col.genderAgeCategory .wrapper span");
            string timeRaw = SafeText(row, ".results-col.individualResultValue .wrapper > span:first-child");

            if (string.IsNullOrEmpty(name) && string.IsNullOrEmpty(bib))
                return null;

            // Пол — по иконке
            string gender = "";
            try
            {
                var icon = row.FindElements(By.CssSelector(".results-col.participant .icon")).FirstOrDefault();
                if (icon != null)
                {
                    string cls = icon.GetAttribute("class") ?? "";
                    if (cls.Contains("female")) gender = "Ж";
                    else if (cls.Contains("male")) gender = "М";
                }
            }
            catch { }

            // Категория — оставляем полный вид ("М 30-39"), это же и есть категория у организатора
            string category = catFull;

            // Имя
            name = NormalizeName(name);

            string last = "", first = "";
            if (!string.IsNullOrEmpty(name))
            {
                var parts = name.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 2) { last = parts[0]; first = string.Join(" ", parts.Skip(1)); }
                else if (parts.Length == 1) first = parts[0];
            }

            // Время / статус
            string status = "finished";
            string time = "";
            string upper = (timeRaw ?? "").ToUpperInvariant();
            if (upper.Contains("DNS")) status = "DNS";
            else if (upper.Contains("DNF")) status = "DNF";
            else if (upper.Contains("DSQ")) status = "DSQ";
            else if (!string.IsNullOrEmpty(timeRaw) && Regex.IsMatch(timeRaw, @"\d"))
                time = NormalizeTime(timeRaw);
            else
                status = "DNS";

            return new ParticipantRecord
            {
                Number = bib ?? "",
                FirstName = first,
                LastName = last,
                OfficialTime = time,
                Status = status,
                Gender = gender,
                Category = category,
                Club = club ?? "",
                Place = "" // пересчитывается в DataProcessingService
            };
        }

        private static string SafeText(IWebElement parent, string selector)
        {
            try
            {
                var el = parent.FindElements(By.CssSelector(selector)).FirstOrDefault();
                return el?.Text?.Trim() ?? "";
            }
            catch { return ""; }
        }

        private string GetFirstRowSignature(IWebDriver driver)
        {
            try
            {
                var row = driver.FindElements(By.CssSelector(TableRowSelector)).FirstOrDefault();
                if (row == null) return null;
                string bib = SafeText(row, ".results-col.bibnumber .wrapper span");
                string place = SafeText(row, ".results-col.position .wrapper span");
                return $"{bib}|{place}";
            }
            catch { return null; }
        }

        private bool TryGoToNextPage(IWebDriver driver, int currentPage)
        {
            int target = currentPage + 1;

            for (int attempt = 0; attempt < 3; attempt++)
            {
                IWebElement pagination = null;
                try
                {
                    pagination = driver.FindElements(By.CssSelector(PaginationSelector))
                                        .FirstOrDefault(p => p.Displayed);
                }
                catch { }

                if (pagination == null) return false;

                List<IWebElement> links;
                try { links = pagination.FindElements(By.CssSelector("a.btn")).ToList(); }
                catch (StaleElementReferenceException) { continue; }

                // 1) Прямая ссылка на следующую страницу
                var next = links.FirstOrDefault(l =>
                {
                    try { return l.Text.Trim() == target.ToString(); }
                    catch { return false; }
                });
                if (next != null)
                    return ClickAndWait(driver, next, target);

                // 2) Кнопка «...» — расширяем окно пагинации
                var ellipsis = links.FirstOrDefault(l =>
                {
                    try
                    {
                        string t = l.Text.Trim();
                        return t == "..." || t == "…";
                    }
                    catch { return false; }
                });
                if (ellipsis != null)
                {
                    try { ellipsis.Click(); }
                    catch { ((IJavaScriptExecutor)driver).ExecuteScript("arguments[0].click();", ellipsis); }
                    System.Threading.Thread.Sleep(400);
                    continue;
                }

                // 3) Ничего — последняя страница
                Console.WriteLine("      Следующая страница не найдена.");
                return false;
            }
            return false;
        }

        private bool ClickAndWait(IWebDriver driver, IWebElement link, int targetPage)
        {
            string beforeSig = GetFirstRowSignature(driver);

            try { link.Click(); }
            catch { ((IJavaScriptExecutor)driver).ExecuteScript("arguments[0].click();", link); }

            try
            {
                var wait = new WebDriverWait(driver, TimeSpan.FromSeconds(30));
                wait.Until(d =>
                {
                    try
                    {
                        string nowSig = GetFirstRowSignature(d);
                        return !string.IsNullOrEmpty(nowSig) && nowSig != beforeSig;
                    }
                    catch { return false; }
                });
                System.Threading.Thread.Sleep(300);
                Console.WriteLine($"      → страница {targetPage} OK");
                return true;
            }
            catch (WebDriverTimeoutException)
            {
                Console.WriteLine($"      Таймаут ожидания страницы {targetPage}");
                return false;
            }
        }

        private string BuildUrl(string url, string raceId)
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
                if (p.StartsWith("raceId=", StringComparison.OrdinalIgnoreCase))
                { list.Add($"raceId={raceId}"); replaced = true; }
                else list.Add(p);
            }
            if (!replaced) list.Add($"raceId={raceId}");

            return baseUrl + "?" + string.Join("&", list);
        }

        private string NormalizeTime(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            string cleaned = Regex.Replace(raw, @"[^\d:.,]", "").Replace(',', '.');
            var parts = cleaned.Split(':');

            if (parts.Length == 2)
                return $"00:{parts[0].PadLeft(2, '0')}:{parts[1].PadLeft(2, '0')}.00";

            if (parts.Length == 3)
            {
                string h = parts[0].PadLeft(2, '0');
                string m = parts[1].PadLeft(2, '0');
                string s = parts[2];
                string ms = "00";
                if (s.Contains('.'))
                {
                    var sp = s.Split('.');
                    s = sp[0].PadLeft(2, '0');
                    string rawMs = sp[1];
                    if (rawMs.Length == 1) rawMs = rawMs.PadRight(2, '0');
                    else if (rawMs.Length > 2) rawMs = rawMs.Substring(0, 2);
                    ms = rawMs;
                }
                else s = s.PadLeft(2, '0');
                return $"{h}:{m}:{s}.{ms}";
            }
            return cleaned;
        }

        /// <summary>
        /// Приводит ФИО к виду «Фамилия Имя» с заглавной буквой в каждом слове.
        /// "МАЦНЕВ АЛЕКСЕЙ"    → "Мацнев Алексей"
        /// "котков андрей"     → "Котков Андрей"
        /// "ASKEROV ALEKSANDR" → "Askerov Aleksandr"
        /// "ИВАНОВ И.И."       → "Иванов И.И."
        /// "Анна-Мария ПЕТРОВА" → "Анна-Мария Петрова"
        /// "О'Брайен Патрик"    → "О'брайен Патрик"  ← апостроф не учитываем
        /// </summary>
        private static string NormalizeName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "";

            var sb = new StringBuilder(name.Length);
            bool capitalizeNext = true;

            foreach (char c in name)
            {
                if (char.IsWhiteSpace(c) || c == '-' || c == '(' || c == '.' || c == '/')
                {
                    sb.Append(c);
                    capitalizeNext = true;                 // после пробела/дефиса/точки — снова заглавная
                }
                else if (char.IsLetter(c))
                {
                    sb.Append(capitalizeNext ? char.ToUpperInvariant(c) : char.ToLowerInvariant(c));
                    capitalizeNext = false;
                }
                else
                {
                    // цифры, кавычки и прочее — как есть
                    sb.Append(c);
                    capitalizeNext = false;
                }
            }
            return sb.ToString();
        }

        private class RaceInfo
        {
            public string id { get; set; }
            public string title { get; set; }
        }
    }
}
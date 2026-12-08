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
    public class ResultsZonePageParserService : IPageParserService
    {
        private readonly IPaginationHandler _paginationHandler;
        private readonly string _basePath;

        // Актуальные селекторы results.zone (2026)
        private const string TableRowsSelector = "table#heats-table tbody tr[data-pk]";
        private const string NextPageButtonSelector = "ul.pagination button[aria-label='Go to next page']";

        public ResultsZonePageParserService(IPaginationHandler paginationHandler, string basePath)
        {
            _paginationHandler = paginationHandler;
            _basePath = basePath;
        }

        public string ExtractEventTitle(IWebDriver driver)
        {
            try
            {
                var breadcrumbItems = driver.FindElements(By.CssSelector("ol.breadcrumb li"));
                if (breadcrumbItems.Count >= 2)
                {
                    string text = breadcrumbItems[1].Text?.Trim();
                    if (!string.IsNullOrEmpty(text)) return text;
                }
            }
            catch { }

            try
            {
                string title = driver.Title;
                if (!string.IsNullOrEmpty(title))
                {
                    var parts = title.Split(new[] { "—" }, StringSplitOptions.None);
                    if (parts.Length >= 2)
                        return parts[1].Trim().Replace(" :: Результаты", "").Trim();
                }
            }
            catch { }

            return null;
        }

        public string ExtractEventDate(IWebDriver driver)
        {
            // Основной путь — window.general.race.start_time (ISO 8601)
            try
            {
                var js = (IJavaScriptExecutor)driver;
                string startTime = js.ExecuteScript(
                    "return (window.general && window.general.race && window.general.race.start_time) || null;")?.ToString();

                if (!string.IsNullOrEmpty(startTime) && DateTime.TryParse(startTime, out var dt))
                    return dt.ToString("dd.MM.yyyy");
            }
            catch { }

            // Фолбэк — ищем дату в тексте страницы
            try
            {
                string body = driver.FindElement(By.TagName("body")).Text;
                var m = Regex.Match(body, @"\b\d{2}\.\d{2}\.\d{4}\b");
                if (m.Success) return m.Value;
            }
            catch { }

            return null;
        }

        public List<string> GetAvailableFormats(IWebDriver driver)
        {
            var result = new List<string>();

            var match = Regex.Match(driver.Url, @"/races/(\d+)/results");
            if (match.Success)
            {
                result.Add(match.Groups[1].Value);
                return result;
            }

            var links = driver.FindElements(By.CssSelector("a[href*='/races/']"));
            foreach (var link in links)
            {
                string href = link.GetAttribute("href");
                if (string.IsNullOrWhiteSpace(href)) continue;

                var parts = href.Split('/');
                for (int i = 0; i < parts.Length - 1; i++)
                {
                    if (parts[i] == "races" && int.TryParse(parts[i + 1], out _))
                    {
                        string raceId = parts[i + 1];
                        if (!result.Contains(raceId)) result.Add(raceId);
                        break;
                    }
                }
            }
            return result;
        }

        public List<ParticipantRecord> ParseFormat(IWebDriver driver, string format)
        {
            var records = new List<ParticipantRecord>();
            int page = 1;
            const int maxPages = 100;

            while (page <= maxPages)
            {
                try
                {
                    new WebDriverWait(driver, TimeSpan.FromSeconds(20))
                        .Until(d => d.FindElements(By.CssSelector(TableRowsSelector)).Count > 0);
                }
                catch (WebDriverTimeoutException)
                {
                    Console.WriteLine($"  Таблица не появилась на странице {page} для заезда {format}");
                    break;
                }

                var rows = driver.FindElements(By.CssSelector(TableRowsSelector));
                if (rows.Count == 0) break;

                string firstPk = rows[0].GetAttribute("data-pk");
                Console.WriteLine($"  Страница {page}: строк {rows.Count}, первый bib={firstPk}");

                foreach (var row in rows)
                {
                    var rec = ParseRow(row, format);
                    if (rec != null) records.Add(rec);
                }

                if (!TryGoToNextPage(driver, firstPk))
                {
                    Console.WriteLine("  Достигнут конец списка.");
                    break;
                }

                page++;
            }

            return records;
        }

        /// <summary>
        /// Парсит одну строку. Место НЕ читается из HTML — оно будет рассчитано
        /// в DataProcessingService.CalculatePlaces по времени.
        /// </summary>
        private ParticipantRecord ParseRow(IWebElement row, string format)
        {
            try
            {
                string pk = row.GetAttribute("data-pk") ?? "";

                // Строим словарь col-index → ячейка (устойчиво к отсутствию мобильных/десктопных ячеек)
                var cellsByIndex = new Dictionary<int, IWebElement>();
                foreach (var cell in row.FindElements(By.CssSelector("td[aria-colindex]")))
                {
                    if (int.TryParse(cell.GetAttribute("aria-colindex"), out int idx))
                        cellsByIndex[idx] = cell;
                }

                // 5 — bib (номер)
                string number = pk;
                if (cellsByIndex.TryGetValue(5, out var numCell))
                {
                    var bib = numCell.FindElements(By.CssSelector(".bib")).FirstOrDefault();
                    if (bib != null) number = bib.Text.Trim();
                }

                // 6 — пол (иконка fa-mars / fa-venus)
                string gender = "";
                if (cellsByIndex.TryGetValue(6, out var genCell))
                {
                    var icon = genCell.FindElements(By.CssSelector("i")).FirstOrDefault();
                    if (icon != null)
                    {
                        string cls = icon.GetAttribute("class") ?? "";
                        if (cls.Contains("fa-mars")) gender = "М";
                        else if (cls.Contains("fa-venus")) gender = "Ж";
                    }
                }

                // 7 — ФИО
                string fullName = "";
                if (cellsByIndex.TryGetValue(7, out var nameCell))
                {
                    var nameEl = nameCell.FindElements(By.CssSelector(".participant-summary__name")).FirstOrDefault();
                    if (nameEl != null) fullName = nameEl.Text.Trim();
                }

                // 8 — категория
                string category = "";
                if (cellsByIndex.TryGetValue(8, out var catCell))
                {
                    var catSpan = catCell.FindElements(By.CssSelector(".category")).FirstOrDefault();
                    if (catSpan != null) category = catSpan.Text.Trim();
                }

                // 11 — результат (время или DNF/DNS/DSQ)
                string rawResult = "";
                if (cellsByIndex.TryGetValue(11, out var resCell))
                    rawResult = resCell.Text.Trim();

                // Разбираем ФИО: "Фамилия Имя [Отчество]"
                string lastName = "", firstName = "";
                var nameParts = fullName.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                if (nameParts.Length >= 2)
                {
                    lastName = nameParts[0];
                    firstName = string.Join(" ", nameParts.Skip(1));
                }
                else if (nameParts.Length == 1)
                {
                    firstName = nameParts[0];
                }

                // Статус + время
                string status = "finished";
                string time = "";
                string upper = rawResult.ToUpperInvariant();
                if (upper == "DNF") status = "DNF";
                else if (upper == "DNS") status = "DNS";
                else if (upper == "DSQ") status = "DSQ";
                else if (string.IsNullOrEmpty(rawResult) || rawResult == "-" || rawResult == "—") status = "DNS";
                else time = NormalizeTime(rawResult);

                return new ParticipantRecord
                {
                    Number = number,
                    FirstName = firstName,
                    LastName = lastName,
                    OfficialTime = time,
                    Status = status,
                    Format = format,
                    Gender = gender,
                    Category = category,
                    Place = "" // ← заполняется в DataProcessingService.CalculatePlaces
                };
            }
            catch (Exception ex)
            {
                Console.WriteLine($"  Ошибка разбора строки: {ex.Message}");
                return null;
            }
        }

        private bool TryGoToNextPage(IWebDriver driver, string prevFirstPk)
        {
            try
            {
                var js = (IJavaScriptExecutor)driver;

                var nextBtn = driver.FindElements(By.CssSelector(NextPageButtonSelector))
                                    .FirstOrDefault(b => b.Displayed);
                if (nextBtn == null) return false;

                var parent = nextBtn.FindElement(By.XPath(".."));
                string parentClass = parent.GetAttribute("class") ?? "";
                string ariaDisabled = nextBtn.GetAttribute("aria-disabled") ?? "";
                if (parentClass.Contains("disabled") || ariaDisabled.Equals("true", StringComparison.OrdinalIgnoreCase))
                    return false;

                try { nextBtn.Click(); }
                catch { js.ExecuteScript("arguments[0].click();", nextBtn); }

                new WebDriverWait(driver, TimeSpan.FromSeconds(20))
                    .Until(d =>
                    {
                        var newRows = d.FindElements(By.CssSelector(TableRowsSelector));
                        if (newRows.Count == 0) return false;
                        string pk = newRows[0].GetAttribute("data-pk");
                        return !string.IsNullOrEmpty(pk) && pk != prevFirstPk;
                    });

                return true;
            }
            catch (WebDriverTimeoutException)
            {
                Console.WriteLine("  Таймаут ожидания смены страницы.");
                return false;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"  Ошибка пагинации: {ex.Message}");
                return false;
            }
        }

        public List<ParticipantRecord> CollectAllRecords(IWebDriver driver)
        {
            var allRecords = new List<ParticipantRecord>();
            var raceIds = GetAvailableFormats(driver);
            string originalUrl = driver.Url;

            Console.WriteLine($"Найдено заездов: {raceIds.Count}");

            foreach (var raceId in raceIds)
            {
                string raceUrl = $"https://results.zone/{_basePath}/races/{raceId}/results";

                if (!driver.Url.EndsWith($"/races/{raceId}/results", StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        Console.WriteLine($"  Переход на {raceUrl}");
                        driver.Navigate().GoToUrl(raceUrl);

                        new WebDriverWait(driver, TimeSpan.FromSeconds(20))
                            .Until(d => d.FindElements(By.CssSelector(TableRowsSelector)).Count > 0);
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"  Не удалось перейти на {raceUrl}: {ex.Message}");
                        continue;
                    }
                }

                Console.WriteLine($"Парсим заезд ID: {raceId}");
                var records = ParseFormat(driver, raceId);
                foreach (var rec in records) rec.Format = raceId;

                Console.WriteLine($"  Загружено записей: {records.Count}");
                allRecords.AddRange(records);
            }

            try { driver.Navigate().GoToUrl(originalUrl); } catch { }

            return allRecords;
        }

        public Dictionary<string, string> GetRaceNames(IWebDriver driver)
        {
            var result = new Dictionary<string, string>();

            try
            {
                var js = (IJavaScriptExecutor)driver;
                string id = js.ExecuteScript("return window.general?.race?.id?.toString() ?? null;")?.ToString();
                string name = js.ExecuteScript("return window.general?.race?.name ?? null;")?.ToString();
                if (!string.IsNullOrEmpty(id) && !string.IsNullOrEmpty(name))
                    result[id] = name;
            }
            catch { }

            try
            {
                var cards = driver.FindElements(By.CssSelector("article.card .card-title a"));
                foreach (var a in cards)
                {
                    string href = a.GetAttribute("href");
                    if (string.IsNullOrEmpty(href)) continue;
                    var match = Regex.Match(href, @"/races/(\d+)/results");
                    if (match.Success)
                    {
                        string id = match.Groups[1].Value;
                        string name = a.Text.Trim();
                        if (!string.IsNullOrEmpty(name) && !result.ContainsKey(id))
                            result[id] = name;
                    }
                }
            }
            catch { }

            return result;
        }

        private string NormalizeTime(string time)
        {
            if (string.IsNullOrWhiteSpace(time)) return "";

            // HH:MM:SS[.ms]
            var m = Regex.Match(time.Trim(), @"^(\d{1,2}):(\d{2}):(\d{2})(?:\.(\d{1,3}))?$");
            if (m.Success)
            {
                string h = m.Groups[1].Value.PadLeft(2, '0');
                string min = m.Groups[2].Value;
                string sec = m.Groups[3].Value;
                string ms = m.Groups[4].Success
                    ? m.Groups[4].Value.PadRight(2, '0').Substring(0, 2)
                    : "00";
                return $"{h}:{min}:{sec}.{ms}";
            }

            // MM:SS
            m = Regex.Match(time.Trim(), @"^(\d{1,2}):(\d{2})$");
            if (m.Success)
                return $"00:{m.Groups[1].Value.PadLeft(2, '0')}:{m.Groups[2].Value}.00";

            return time.Trim();
        }
    }
}
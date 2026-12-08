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
    public class ProCyclingStatsPageParserService : IPageParserService
    {
        private const string TableSelector = "table.results, table.basic";

        // ---------------------------------------------------------------
        //  Метаданные
        // ---------------------------------------------------------------

        public string ExtractEventTitle(IWebDriver driver)
        {
            try
            {
                // На PCS заголовок страницы содержит " > " — берём всё после него
                string title = driver.Title?.Trim();
                if (!string.IsNullOrEmpty(title) && title.Contains(">"))
                {
                    var parts = title.Split('>');
                    string last = parts.Last().Trim();
                    if (!string.IsNullOrEmpty(last) && last.Length > 3)
                        return last;
                }

                var h1 = driver.FindElements(By.CssSelector("h1")).FirstOrDefault();
                if (h1 != null && !string.IsNullOrWhiteSpace(h1.Text))
                {
                    string text = h1.Text.Trim();
                    // Убираем префикс "2026 >"
                    var m = Regex.Match(text, @"^\d{4}\s*>\s*(.+)$");
                    if (m.Success) return m.Groups[1].Value.Trim();
                    return text;
                }
            }
            catch { }
            return null;
        }

        public string ExtractEventDate(IWebDriver driver)
        {
            try
            {
                string body = driver.FindElement(By.TagName("body")).Text;

                // "12 April 2026" или "12 April, 2026"
                var m = Regex.Match(body,
                    @"\b(\d{1,2})\s+(January|February|March|April|May|June|July|August|September|October|November|December),?\s+(\d{4})\b",
                    RegexOptions.IgnoreCase);
                if (m.Success)
                {
                    return $"{m.Groups[1].Value.PadLeft(2, '0')}.{MonthToNumber(m.Groups[2].Value):D2}.{m.Groups[3].Value}";
                }

                // ISO
                m = Regex.Match(body, @"\b(\d{4})-(\d{2})-(\d{2})\b");
                if (m.Success)
                    return $"{m.Groups[3].Value}.{m.Groups[2].Value}.{m.Groups[1].Value}";
            }
            catch { }
            return null;
        }

        // ---------------------------------------------------------------
        //  Формат: определяется из URL (gc / stage)
        // ---------------------------------------------------------------

        public List<string> GetAvailableFormats(IWebDriver driver)
        {
            string url = (driver.Url ?? "").ToLowerInvariant();

            if (url.Contains("/gc"))
                return new List<string> { "GC" };

            if (url.Contains("/stage"))
            {
                var m = Regex.Match(url, @"/stage-(\d+)");
                return new List<string> { m.Success ? $"Stage {m.Groups[1].Value}" : "Stage" };
            }

            // Фолбэк, чтобы Format гарантированно был не null
            return new List<string> { "default" };
        }

        // ---------------------------------------------------------------
        //  Парсинг
        // ---------------------------------------------------------------

        public List<ParticipantRecord> ParseFormat(IWebDriver driver, string format)
        {
            var records = new List<ParticipantRecord>();

            try
            {
                new WebDriverWait(driver, TimeSpan.FromSeconds(20))
                    .Until(d => d.FindElements(By.CssSelector(TableSelector)).Count > 0);
            }
            catch (WebDriverTimeoutException)
            {
                Console.WriteLine("  Таблица результатов не появилась.");
                return records;
            }

            // Небольшая пауза — PCS иногда дорисовывает ячейки через JS
            System.Threading.Thread.Sleep(500);

            var tables = driver.FindElements(By.CssSelector(TableSelector));
            foreach (var table in tables)
            {
                List<string> headers;
                try
                {
                    headers = table.FindElements(By.CssSelector("thead th"))
                                   .Select(th => th.Text.Trim())
                                   .ToList();
                }
                catch (StaleElementReferenceException) { continue; }

                if (headers.Count == 0) continue;

                int idxRnk = headers.FindIndex(h => h.Equals("Rnk", StringComparison.OrdinalIgnoreCase));
                int idxRider = headers.FindIndex(h => h.Equals("Rider", StringComparison.OrdinalIgnoreCase) ||
                                                       h.Equals("Name", StringComparison.OrdinalIgnoreCase));
                int idxTime = headers.FindIndex(h => h.Equals("Time", StringComparison.OrdinalIgnoreCase));
                int idxBib = headers.FindIndex(h => h.Equals("BIB", StringComparison.OrdinalIgnoreCase));
                int idxTeam = headers.FindIndex(h => h.Equals("Team", StringComparison.OrdinalIgnoreCase));

                if (idxRnk == -1 || idxRider == -1 || idxTime == -1)
                    continue;

                TimeSpan? baseTime = null; // время лидера (Rnk = 1)

                List<IWebElement> rows;
                try { rows = table.FindElements(By.CssSelector("tbody tr")).ToList(); }
                catch (StaleElementReferenceException) { continue; }

                foreach (var row in rows)
                {
                    List<IWebElement> cells;
                    try { cells = row.FindElements(By.CssSelector("td")).ToList(); }
                    catch (StaleElementReferenceException) { continue; }

                    if (cells.Count <= Math.Max(idxRnk, Math.Max(idxRider, idxTime))) continue;

                    string rnkText = SafeText(cells[idxRnk]);
                    string riderFull = SafeText(cells[idxRider]);
                    string timeRaw = SafeText(cells[idxTime]);

                    if (string.IsNullOrEmpty(riderFull) && string.IsNullOrEmpty(timeRaw))
                        continue;

                    // --- Место / статус ---
                    int rnk = 0;
                    string status = "finished";
                    string upperRnk = rnkText.ToUpperInvariant();

                    if (upperRnk == "DNF") status = "DNF";
                    else if (upperRnk == "DNS") status = "DNS";
                    else if (upperRnk == "DSQ") status = "DSQ";
                    else if (!int.TryParse(rnkText, out rnk) || rnk <= 0)
                    {
                        // Пустая/некорректная ячейка, но есть гонщик — вероятно, статус неизвестен
                        continue;
                    }

                    string bib = idxBib >= 0 && idxBib < cells.Count ? SafeText(cells[idxBib]) : "";
                    string team = idxTeam >= 0 && idxTeam < cells.Count ? SafeText(cells[idxTeam]) : "";

                    // --- Время ---
                    string officialTime = "";
                    if (status == "finished" && !string.IsNullOrWhiteSpace(timeRaw))
                    {
                        // Убираем возможные суффиксы типа "s.t.", "..." после числа
                        var tm = Regex.Match(timeRaw, @"(\d{1,2}:\d{2}(?::\d{2})?(?:[.,]\d+)?)");
                        string timeClean = tm.Success ? tm.Value : timeRaw;

                        TimeSpan? parsed = ParseTime(timeClean);

                        if (rnk == 1)
                        {
                            baseTime = parsed;
                            officialTime = NormalizeTime(parsed);
                        }
                        else if (baseTime.HasValue && parsed.HasValue)
                        {
                            var total = baseTime.Value + parsed.Value;
                            officialTime = NormalizeTime(total);
                        }
                    }

                    // --- Имя: "Фамилия Имя" (первый токен — фамилия) ---
                    string lastName = "", firstName = "";
                    if (!string.IsNullOrWhiteSpace(riderFull))
                    {
                        // У PCS в ячейке бывает флаг + ссылка; .Text даёт только текст
                        var parts = riderFull.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                        if (parts.Length >= 2)
                        {
                            lastName = parts[0];
                            firstName = string.Join(" ", parts.Skip(1));
                        }
                        else if (parts.Length == 1)
                        {
                            firstName = parts[0];
                        }
                    }

                    records.Add(new ParticipantRecord
                    {
                        Number = bib,
                        FirstName = firstName,
                        LastName = lastName,
                        OfficialTime = officialTime,
                        Status = status,
                        Gender = "",
                        Category = "",
                        Club = team,
                        Format = format,  // ★ ключевое исправление
                        Place = ""        // пересчитывается в DataProcessingService
                    });
                }
            }

            return records;
        }

        public List<ParticipantRecord> CollectAllRecords(IWebDriver driver)
        {
            var all = new List<ParticipantRecord>();
            var formats = GetAvailableFormats(driver);

            foreach (var fmt in formats)
            {
                Console.WriteLine($"  Парсим: {fmt}");
                var recs = ParseFormat(driver, fmt);
                Console.WriteLine($"    Записей: {recs.Count}");
                all.AddRange(recs);
            }

            return all;
        }

        public Dictionary<string, string> GetRaceNames(IWebDriver driver)
        {
            var dict = new Dictionary<string, string>();
            foreach (var f in GetAvailableFormats(driver))
                dict[f] = f;
            return dict;
        }

        // ---------------------------------------------------------------
        //  Helpers
        // ---------------------------------------------------------------

        private static string SafeText(IWebElement el)
        {
            try { return el.Text?.Trim() ?? ""; }
            catch (StaleElementReferenceException) { return ""; }
            catch { return ""; }
        }

        /// <summary>
        /// Парсит строку времени. Поддерживает:
        /// "3:45:12", "+0:36", "+1:23:45", "0:36", "3:45:12.34", "3:45:12,34"
        /// </summary>
        private static TimeSpan? ParseTime(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;

            string cleaned = raw.Trim().Replace(',', '.');
            if (cleaned.StartsWith("+")) cleaned = cleaned.Substring(1).Trim();

            var parts = cleaned.Split(':');

            if (parts.Length == 2)
            {
                if (int.TryParse(parts[0], out int mm) && double.TryParse(parts[1], out double ss))
                    return TimeSpan.FromMinutes(mm) + TimeSpan.FromSeconds(ss);
            }
            else if (parts.Length == 3)
            {
                if (int.TryParse(parts[0], out int h) &&
                    int.TryParse(parts[1], out int m) &&
                    double.TryParse(parts[2], out double s))
                {
                    return TimeSpan.FromHours(h) + TimeSpan.FromMinutes(m) + TimeSpan.FromSeconds(s);
                }
            }

            return null;
        }

        private static string NormalizeTime(TimeSpan? ts)
        {
            if (!ts.HasValue) return "";
            var t = ts.Value;
            return $"{t.Hours:D2}:{t.Minutes:D2}:{t.Seconds:D2}.{t.Milliseconds / 10:D2}";
        }

        private static int MonthToNumber(string month)
        {
            var months = new[]
            {
                "january", "february", "march", "april", "may", "june",
                "july", "august", "september", "october", "november", "december"
            };
            int idx = Array.IndexOf(months, month.ToLowerInvariant());
            return idx >= 0 ? idx + 1 : 1;
        }
    }
}
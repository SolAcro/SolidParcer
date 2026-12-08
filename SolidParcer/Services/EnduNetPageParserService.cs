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
    public class EnduNetPageParserService : IPageParserService
    {
        private const string OptionButtonSelector = "button, a";

        // ★ Фильтр по стране: оставляем только Беларусь (BY) или тех, у кого страна не указана.
        // Чтобы отключить — поставь FilterByCountry = false.
        private const string TargetCountryCode = "BY";
        private const bool FilterByCountry = true;

        private static readonly string[] ServiceButtonKeywords =
        {
            "go to the event page", "results", "xls", "pdf", "next", "previous",
            "»", "«", "sign in", "events", "calendar", "shop", "blog", "stories",
            "community", "solutions", "premium", "login", "register", "download",
            "overall ranking"
        };

        private static readonly Regex LineBreakRegex =
            new Regex(@"<br\s*/?>|\r\n|\r|\n", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex TimeRegex =
            new Regex(@"\d{1,2}:\d{2}(?::\d{2})?(?:[.,]\d+)?", RegexOptions.Compiled);

        // ---------------------------------------------------------------
        //  Метаданные
        // ---------------------------------------------------------------

        public string ExtractEventTitle(IWebDriver driver)
        {
            try
            {
                var h1 = driver.FindElements(By.CssSelector("h1")).FirstOrDefault();
                if (h1 != null && !string.IsNullOrWhiteSpace(h1.Text))
                    return h1.Text.Trim();

                string title = driver.Title;
                if (!string.IsNullOrEmpty(title))
                {
                    var parts = title.Split(new[] { " - " }, StringSplitOptions.None);
                    if (parts.Length > 0) return parts[0].Trim();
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

                var m = Regex.Match(body,
                    @"\b\d{1,2}\s+(January|February|March|April|May|June|July|August|September|October|November|December)\s+\d{4}\b",
                    RegexOptions.IgnoreCase);
                if (m.Success) return m.Value;

                m = Regex.Match(body,
                    @"\b(January|February|March|April|May|June|July|August|September|October|November|December)\s+\d{1,2},?\s+\d{4}\b",
                    RegexOptions.IgnoreCase);
                if (m.Success) return m.Value;

                m = Regex.Match(body, @"\b\d{1,2}\.\d{1,2}\.\d{4}\b");
                if (m.Success) return m.Value;

                m = Regex.Match(body, @"\b\d{4}-\d{2}-\d{2}\b");
                if (m.Success) return m.Value;

                m = Regex.Match(body, @"\b20\d{2}\b");
                if (m.Success) return m.Value;
            }
            catch { }
            return null;
        }

        // ---------------------------------------------------------------
        //  Опции протокола
        // ---------------------------------------------------------------

        public List<string> GetAvailableFormats(IWebDriver driver)
        {
            var formats = new List<string>();
            try
            {
                var candidates = driver.FindElements(By.CssSelector(OptionButtonSelector));
                foreach (var el in candidates)
                {
                    string text = el.Text?.Trim();
                    if (string.IsNullOrEmpty(text)) continue;

                    string lower = text.ToLowerInvariant();
                    if (ServiceButtonKeywords.Any(k => lower.Contains(k))) continue;

                    bool looksLikeOption =
                        lower.Contains("general") ||
                        lower.Contains("male") ||
                        lower.Contains("female") ||
                        lower.Contains("categoria") ||
                        lower.Contains("assoluta");

                    if (looksLikeOption && text.Length < 60 && !formats.Contains(text))
                        formats.Add(text);
                }
            }
            catch { }

            if (formats.Count == 0) formats.Add("default");
            return formats;
        }

        // ---------------------------------------------------------------
        //  Парсинг одной опции
        // ---------------------------------------------------------------

        public List<ParticipantRecord> ParseFormat(IWebDriver driver, string format)
        {
            if (format != "default")
            {
                if (!ActivateOption(driver, format))
                {
                    Console.WriteLine($"  Опция '{format}' не активировалась, пропускаем.");
                    return new List<ParticipantRecord>();
                }
            }

            var wait = new WebDriverWait(driver, TimeSpan.FromSeconds(20));
            try
            {
                wait.Until(d => d.FindElements(By.CssSelector("table")).Any(t =>
                {
                    var h = t.FindElements(By.CssSelector("thead th"))
                             .Select(th => th.Text.ToLowerInvariant()).ToList();
                    return h.Any(x => x.Contains("race time"));
                }));
            }
            catch (WebDriverTimeoutException)
            {
                Console.WriteLine($"  Таблица с 'Race time' не появилась для '{format}'.");
                return new List<ParticipantRecord>();
            }

            ScrollToLoadAllRows(driver);

            var records = new List<ParticipantRecord>();
            int totalParsed = 0;
            int totalKept = 0;

            var tables = driver.FindElements(By.CssSelector("table"));
            foreach (var table in tables)
            {
                var headerRow = table.FindElements(By.CssSelector("thead tr")).FirstOrDefault();
                if (headerRow == null) continue;

                var headers = headerRow.FindElements(By.CssSelector("th"))
                                       .Select(th => th.Text.Trim().ToLowerInvariant())
                                       .ToList();

                int idxBib = headers.FindIndex(h => h.Contains("bib") || h == "number");
                int idxName = headers.FindIndex(h => h.Contains("athlete") || h.Contains("name"));
                int idxRaceTime = headers.FindIndex(h => h.Contains("race time"));
                int idxCategory = headers.FindIndex(h =>
                    h == "cat" || h.StartsWith("cat ") || h.StartsWith("cat.") ||
                    h.Contains("category") || h.Contains("categoria"));

                // Колонка страны/национальности — если она есть в таблице, приоритет у неё.
                int idxCountry = headers.FindIndex(h =>
                    h == "country" || h == "nat" || h == "nation" || h == "nationality" ||
                    h.Contains("country") || h.Contains("nationality"));

                if (idxRaceTime == -1) idxRaceTime = headers.FindLastIndex(h => h.Contains("time"));
                if (idxRaceTime == -1 || idxName == -1) continue;

                var rows = table.FindElements(By.CssSelector("tbody tr"));
                foreach (var row in rows)
                {
                    var cells = row.FindElements(By.CssSelector("td"));
                    if (cells.Count <= Math.Max(idxRaceTime, idxName)) continue;

                    totalParsed++;

                    // --- Номер ---
                    string bib = idxBib >= 0 && idxBib < cells.Count ? cells[idxBib].Text.Trim() : "";

                    // --- Ячейка имени: первая строка = ФИО, вторая = флаг · клуб ---
                    string rawName = cells[idxName].Text.Trim();
                    var nameLines = LineBreakRegex.Split(rawName);

                    string cleanName = nameLines.FirstOrDefault()?.Trim() ?? "";
                    if (string.IsNullOrEmpty(cleanName)) continue;

                    string lastName = "", firstName = "";
                    var nameParts = cleanName.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                    if (nameParts.Length >= 2)
                    {
                        lastName = nameParts[0];
                        firstName = string.Join(" ", nameParts.Skip(1));
                    }
                    else if (nameParts.Length == 1)
                    {
                        firstName = nameParts[0];
                    }

                    // --- Страна ---
                    string countryCode = "";

                    // 1. Отдельная колонка, если есть
                    if (idxCountry >= 0 && idxCountry < cells.Count)
                    {
                        string rawCountry = cells[idxCountry].Text.Trim();
                        string firstCountryLine = LineBreakRegex.Split(rawCountry).FirstOrDefault()?.Trim() ?? "";
                        countryCode = NormalizeCountryCode(firstCountryLine);
                    }

                    // 2. Флаг из второй строки ячейки имени
                    if (string.IsNullOrEmpty(countryCode) && nameLines.Length > 1)
                    {
                        string extra = nameLines[1].Trim();
                        int dotPos = extra.IndexOf('·');
                        string flagPart = dotPos >= 0 ? extra.Substring(0, dotPos).Trim() : extra.Trim();
                        countryCode = FlagToCountryCode(flagPart);
                    }

                    // ★ Фильтр: страна != BY и != "" → пропускаем
                    if (FilterByCountry &&
                        !string.IsNullOrEmpty(countryCode) &&
                        !string.Equals(countryCode, TargetCountryCode, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    // --- Категория ---
                    string category = "";
                    if (idxCategory >= 0 && idxCategory < cells.Count)
                    {
                        string rawCat = cells[idxCategory].Text.Trim();
                        category = LineBreakRegex.Split(rawCat).FirstOrDefault()?.Trim() ?? "";
                    }

                    // --- Время: только первое совпадение, "+1:22:19" отбрасываем ---
                    string rawTimeCell = cells[idxRaceTime].Text.Trim();
                    string firstLine = LineBreakRegex.Split(rawTimeCell).FirstOrDefault()?.Trim() ?? "";
                    var timeMatch = TimeRegex.Match(firstLine);
                    string rawTime = timeMatch.Success ? timeMatch.Value : firstLine;

                    string status = "finished";
                    string time = "";
                    string upperTime = rawTime.ToUpperInvariant();
                    if (upperTime.Contains("DNF")) status = "DNF";
                    else if (upperTime.Contains("DNS")) status = "DNS";
                    else if (upperTime.Contains("DSQ")) status = "DSQ";
                    else if (!string.IsNullOrEmpty(rawTime) && Regex.IsMatch(rawTime, @"\d"))
                        time = NormalizeTime(rawTime);
                    else
                        status = "DNS";

                    records.Add(new ParticipantRecord
                    {
                        Number = bib,
                        FirstName = firstName,
                        LastName = lastName,
                        OfficialTime = time,
                        Status = status,
                        Format = format,
                        Gender = "",
                        Category = category,
                        Place = ""
                    });
                    totalKept++;
                }
            }

            if (FilterByCountry)
                Console.WriteLine($"    Фильтр по стране: обработано {totalParsed}, оставлено {totalKept} (BY или не указана)");

            return records;
        }

        // ---------------------------------------------------------------
        //  Все заезды
        // ---------------------------------------------------------------

        public List<ParticipantRecord> CollectAllRecords(IWebDriver driver)
        {
            var allRecords = new List<ParticipantRecord>();

            string currentRaceName = GetCurrentRaceName(driver);
            Console.WriteLine($"=== Текущий заезд: {currentRaceName} ===");
            ParseCurrentRace(driver, allRecords, currentRaceName);

            var otherRaces = GetOtherRaceUrls(driver);
            Console.WriteLine($"Найдено других заездов по ссылкам: {otherRaces.Count}");

            string originalUrl = driver.Url;
            foreach (var item in otherRaces)
            {
                Console.WriteLine($"=== Переключаемся на заезд: {item.name ?? item.url} ===");
                try
                {
                    driver.Navigate().GoToUrl(item.url);
                    new WebDriverWait(driver, TimeSpan.FromSeconds(20))
                        .Until(d => d.FindElements(By.CssSelector("table")).Count > 0);
                    System.Threading.Thread.Sleep(2000);

                    string raceName = GetCurrentRaceName(driver);
                    ParseCurrentRace(driver, allRecords, raceName);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"  Ошибка при переходе на {item.url}: {ex.Message}");
                }
            }

            if (otherRaces.Count == 0)
                Console.WriteLine("  Второй заезд не найден автоматически. Запустите программу с URL второго заезда.");

            try { driver.Navigate().GoToUrl(originalUrl); } catch { }

            return allRecords;
        }

        private void ParseCurrentRace(IWebDriver driver, List<ParticipantRecord> allRecords, string raceName)
        {
            var formats = GetAvailableFormats(driver);
            Console.WriteLine($"  Найдено опций: {formats.Count}");

            foreach (var format in formats)
            {
                Console.WriteLine($"  Парсим опцию: {format}");
                try
                {
                    var records = ParseFormat(driver, format);

                    string fullFormat = string.IsNullOrEmpty(raceName) ? format : $"{raceName} — {format}";
                    foreach (var r in records) r.Format = fullFormat;

                    Console.WriteLine($"    Записей: {records.Count}");
                    allRecords.AddRange(records);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"    Ошибка: {ex.Message}");
                }
            }
        }

        // ---------------------------------------------------------------
        //  Поиск других заездов
        // ---------------------------------------------------------------

        private List<(string url, string name)> GetOtherRaceUrls(IWebDriver driver)
        {
            var result = new List<(string, string)>();
            try
            {
                string currentUrl = driver.Url;
                var evMatch = Regex.Match(currentUrl, @"eventId=(\d+)");
                var raceMatch = Regex.Match(currentUrl, @"raceId=(\d+)");
                if (!evMatch.Success || !raceMatch.Success) return result;

                string currentEventId = evMatch.Groups[1].Value;
                string currentRaceId = raceMatch.Groups[1].Value;

                var links = driver.FindElements(By.CssSelector("a[href*='raceId=']"));
                foreach (var link in links)
                {
                    string href = link.GetAttribute("href") ?? "";
                    var e = Regex.Match(href, @"eventId=(\d+)");
                    var r = Regex.Match(href, @"raceId=(\d+)");
                    if (!e.Success || !r.Success) continue;
                    if (e.Groups[1].Value != currentEventId) continue;
                    if (r.Groups[1].Value == currentRaceId) continue;

                    string name = link.Text?.Trim();
                    if (!result.Any(x => x.Item1 == href))
                        result.Add((href, name));
                }
            }
            catch { }
            return result;
        }

        private string GetCurrentRaceName(IWebDriver driver)
        {
            try
            {
                var activeTab = driver.FindElements(By.CssSelector(
                    ".active, .selected, [aria-selected='true'], [aria-current='page']"))
                    .FirstOrDefault(el =>
                    {
                        string t = el.Text?.Trim() ?? "";
                        return t.Length > 0 && t.Length < 40 &&
                               (t.ToLowerInvariant().Contains("granfondo") ||
                                t.ToLowerInvariant().Contains("mediofondo") ||
                                t.ToLowerInvariant().Contains("gran fondo") ||
                                t.ToLowerInvariant().Contains("medio fondo"));
                    });
                if (activeTab != null) return activeTab.Text.Trim();

                string title = driver.Title ?? "";
                var m = Regex.Match(title, @"(granfondo|mediofondo|gran fondo|medio fondo)", RegexOptions.IgnoreCase);
                if (m.Success) return m.Value;
            }
            catch { }
            return "";
        }

        // ---------------------------------------------------------------
        //  Скролл
        // ---------------------------------------------------------------

        private void ScrollToLoadAllRows(IWebDriver driver)
        {
            var js = (IJavaScriptExecutor)driver;
            int lastCount = 0;
            int stableIterations = 0;
            const int maxStable = 5;
            const int maxIterations = 100;
            int iteration = 0;

            while (stableIterations < maxStable && iteration < maxIterations)
            {
                iteration++;

                var rows = driver.FindElements(By.CssSelector("tbody tr"));
                int currentCount = rows.Count;

                if (currentCount == lastCount) stableIterations++;
                else stableIterations = 0;

                if (currentCount > lastCount)
                    Console.WriteLine($"    Загружено строк: {currentCount}");
                lastCount = currentCount;

                try { js.ExecuteScript("window.scrollTo(0, document.body.scrollHeight);"); } catch { }

                if (rows.Count > 0)
                {
                    try
                    {
                        js.ExecuteScript(
                            "arguments[0].scrollIntoView({block: 'end', behavior: 'instant'});",
                            rows[rows.Count - 1]);
                    }
                    catch { }
                }

                try
                {
                    js.ExecuteScript(@"
                        document.querySelectorAll('*').forEach(function(el) {
                            if (el.scrollHeight > el.clientHeight + 20 &&
                                (el.scrollHeight - el.scrollTop - el.clientHeight) < 100) {
                                el.scrollTop = el.scrollHeight;
                            }
                        });
                    ");
                }
                catch { }

                System.Threading.Thread.Sleep(500);
            }

            Console.WriteLine($"    Прокрутка завершена, итого строк: {lastCount}");
        }

        // ---------------------------------------------------------------
        //  Страна: флаг → ISO-код
        // ---------------------------------------------------------------

        /// <summary>
        /// Превращает эмодзи-флаг (🇧🇾) в ISO-код (BY).
        /// Если во входной строке нет двух подряд идущих региональных индикаторов — возвращает "".
        /// </summary>
        private static string FlagToCountryCode(string flag)
        {
            if (string.IsNullOrEmpty(flag)) return "";

            var elements = new List<string>();
            var e = System.Globalization.StringInfo.GetTextElementEnumerator(flag);
            while (e.MoveNext()) elements.Add(e.GetTextElement());

            if (elements.Count >= 2)
            {
                int c1 = char.ConvertToUtf32(elements[0], 0);
                int c2 = char.ConvertToUtf32(elements[1], 0);
                if (c1 >= 0x1F1E6 && c1 <= 0x1F1FF && c2 >= 0x1F1E6 && c2 <= 0x1F1FF)
                {
                    char l1 = (char)('A' + (c1 - 0x1F1E6));
                    char l2 = (char)('A' + (c2 - 0x1F1E6));
                    return $"{l1}{l2}";
                }
            }
            return "";
        }

        /// <summary>
        /// Приводит строку страны к ISO2-коду. Понимает «BY», «BLR», «Belarus», «Беларусь», эмодзи-флаг.
        /// Если не распознал — "" (что для фильтра значит «не указана» → оставляем).
        /// </summary>
        private static string NormalizeCountryCode(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";

            string trimmed = raw.Trim();

            // Уже ISO2?
            string upper = trimmed.ToUpperInvariant();
            if (upper.Length == 2 && char.IsLetter(upper[0]) && char.IsLetter(upper[1]))
                return upper;

            // ISO3
            if (upper == "BLR") return "BY";

            // Название
            if (upper.StartsWith("BELARUS") ||
                upper.StartsWith("БЕЛАРУС") ||
                upper.StartsWith("БЕЛОРУС"))
                return "BY";

            // Эмодзи-флаг
            return FlagToCountryCode(trimmed);
        }

        // ---------------------------------------------------------------
        //  Вспомогательные
        // ---------------------------------------------------------------

        private bool ActivateOption(IWebDriver driver, string optionText)
        {
            try
            {
                var candidates = driver.FindElements(By.CssSelector(OptionButtonSelector));
                var target = candidates.FirstOrDefault(el =>
                    el.Text?.Trim().Equals(optionText, StringComparison.OrdinalIgnoreCase) == true);

                if (target == null) return false;

                try { target.Click(); }
                catch { ((IJavaScriptExecutor)driver).ExecuteScript("arguments[0].click();", target); }

                System.Threading.Thread.Sleep(1500);
                return true;
            }
            catch { return false; }
        }

        public Dictionary<string, string> GetRaceNames(IWebDriver driver)
        {
            var dict = new Dictionary<string, string>();
            foreach (var f in GetAvailableFormats(driver))
                dict[f] = f;
            return dict;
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
                string hours = parts[0].PadLeft(2, '0');
                string minutes = parts[1].PadLeft(2, '0');
                string seconds = parts[2];
                string ms = "00";
                if (seconds.Contains('.'))
                {
                    var secParts = seconds.Split('.');
                    seconds = secParts[0].PadLeft(2, '0');
                    string rawMs = secParts[1];
                    if (rawMs.Length == 1) rawMs = rawMs.PadRight(2, '0');
                    else if (rawMs.Length > 2) rawMs = rawMs.Substring(0, 2);
                    ms = rawMs;
                }
                else seconds = seconds.PadLeft(2, '0');

                return $"{hours}:{minutes}:{seconds}.{ms}";
            }

            return raw.Trim();
        }
    }
}
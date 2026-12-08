using OpenQA.Selenium;
using OpenQA.Selenium.Support.UI;
using SolidParcer.Interfaces;
using SolidParcer.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace SolidParcer.Services
{
    public class MyRaceInfoPageParserService : IPageParserService
    {
        // ★ Оставляем только заезды с "BIKE" в названии (велоспорт).
        //   Для других ивентов myrace.info поставь false.
        private const bool BikeOnly = true;

        private static readonly string[] KnownRaces =
        {
            "TRAIL 100", "TRAIL 50", "TRAIL 35", "TRAIL 17", "TRAIL 10",
            "TRAIL TEENS", "NORDIC 10", "TRAIL NIGHT", "CANISPRINT",
            "BIKE 125 MTB", "BIKE 125 GRAVEL", "BIKE 65 MTB", "BIKE 65 GRAVEL",
            "BIKE 40 MTB", "BIKE 40 GRAVEL", "SWIM 3", "SWIM 10", "SUP 10"
        };

        // ★ Точные варианты заголовка «клуб» (в нижнем регистре, как получаем из header.Text)
        private static readonly string[] ClubHeaderExact =
        {
            "клуб", "club", "команда", "team"
        };

        // ★ Столбцы, которые НИКОГДА не должны попасть в клуб
        private static readonly string[] NonClubHeaderKeywords =
        {
            "город", "city", "страна", "country", "регион", "region",
            "национ", "nat.", "nat ", "nationality"
        };

        private static readonly Regex LineBreakRegex =
            new Regex(@"<br\s*/?>|\r\n|\r|\n", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        // ---------------------------------------------------------------
        //  Метаданные
        // ---------------------------------------------------------------

        public string ExtractEventTitle(IWebDriver driver)
        {
            try
            {
                string title = driver.Title?.Trim();
                if (!string.IsNullOrEmpty(title))
                {
                    var cut = title.Split(new[] { " | ", " — " }, StringSplitOptions.None);
                    return cut[0].Trim();
                }
                var h1 = driver.FindElements(By.CssSelector("h1")).FirstOrDefault();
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
                string url = driver.Url;
                var m = Regex.Match(url, @"/(\d{2})(\d{2})(\d{2})_");
                if (m.Success)
                {
                    string mm = m.Groups[1].Value;
                    string dd = m.Groups[2].Value;
                    string yy = m.Groups[3].Value;
                    return $"{dd}.{mm}.20{yy}";
                }

                string body = driver.FindElement(By.TagName("body")).Text;
                m = Regex.Match(body, @"\b\d{4}-\d{2}-\d{2}\b");
                if (m.Success) return m.Value;
                m = Regex.Match(body, @"\b\d{1,2}\.\d{1,2}\.\d{4}\b");
                if (m.Success) return m.Value;
                m = Regex.Match(body, @"\b20\d{2}\b");
                if (m.Success) return m.Value;
            }
            catch { }
            return null;
        }

        // ---------------------------------------------------------------
        //  GetAvailableFormats + фильтр BIKE
        // ---------------------------------------------------------------

        public List<string> GetAvailableFormats(IWebDriver driver)
        {
            for (int attempt = 1; attempt <= 3; attempt++)
            {
                try
                {
                    return GetAvailableFormatsInternal(driver);
                }
                catch (StaleElementReferenceException)
                {
                    if (attempt == 3)
                    {
                        Console.WriteLine("    GetAvailableFormats: stale повторился 3 раза, возвращаем default.");
                        return new List<string> { "default" };
                    }
                    Console.WriteLine($"    GetAvailableFormats: stale, повтор {attempt}/3...");
                    System.Threading.Thread.Sleep(1000);
                }
            }
            return new List<string> { "default" };
        }

        private List<string> GetAvailableFormatsInternal(IWebDriver driver)
        {
            var formats = new List<string>();

            // 1) Ссылки с параметром race=/cat=
            var links = driver.FindElements(By.CssSelector("a[href*='race='], a[href*='cat=']"));
            foreach (var link in links)
            {
                string text;
                try { text = link.Text?.Trim() ?? ""; }
                catch (StaleElementReferenceException) { continue; }

                if (string.IsNullOrEmpty(text) || text.Length >= 40) continue;

                if (text.Contains("TRAIL") || text.Contains("BIKE") ||
                    text.Contains("SWIM") || text.Contains("SUP") ||
                    text.Contains("NORDIC") || text.Contains("CANISPRINT") ||
                    text.Contains("GRAVEL") || text.Contains("MTB"))
                {
                    if (!formats.Contains(text)) formats.Add(text);
                }
            }

            // 2) Fallback по KnownRaces — точное совпадение
            if (formats.Count == 0)
            {
                foreach (var raceName in KnownRaces)
                {
                    try
                    {
                        var elements = driver.FindElements(
                            By.XPath($"//*[normalize-space(.)='{raceName}']"));
                        foreach (var e in elements)
                        {
                            try
                            {
                                if (e.Displayed) { formats.Add(raceName); break; }
                            }
                            catch (StaleElementReferenceException) { }
                        }
                    }
                    catch (StaleElementReferenceException) { }
                }
            }

            // 3) Fallback по любым кликабельным
            if (formats.Count == 0)
            {
                var candidates = driver.FindElements(By.CssSelector("a, button, [role='tab']"));
                foreach (var el in candidates)
                {
                    string text;
                    try { text = el.Text?.Trim() ?? ""; }
                    catch (StaleElementReferenceException) { continue; }

                    if (string.IsNullOrEmpty(text) || text.Length >= 40) continue;

                    if (text.Contains("TRAIL") || text.Contains("BIKE") ||
                        text.Contains("SWIM") || text.Contains("SUP") ||
                        text.Contains("NORDIC") || text.Contains("CANISPRINT"))
                    {
                        if (!formats.Contains(text)) formats.Add(text);
                    }
                }
            }

            // ★ Фильтр: оставляем только BIKE-заезды
            if (BikeOnly)
            {
                formats = formats
                    .Where(f => f.IndexOf("BIKE", StringComparison.OrdinalIgnoreCase) >= 0)
                    .ToList();
            }

            if (formats.Count == 0) formats.Add("default");
            return formats;
        }

        // ---------------------------------------------------------------
        //  ParseFormat + retry на Stale
        // ---------------------------------------------------------------

        public List<ParticipantRecord> ParseFormat(IWebDriver driver, string format)
        {
            for (int attempt = 1; attempt <= 3; attempt++)
            {
                try
                {
                    return ParseFormatInternal(driver, format);
                }
                catch (StaleElementReferenceException)
                {
                    if (attempt == 3)
                    {
                        Console.WriteLine($"    ParseFormat '{format}': stale повторился 3 раза, пропускаем.");
                        return new List<ParticipantRecord>();
                    }
                    Console.WriteLine($"    ParseFormat '{format}': stale, повтор {attempt}/3...");
                    System.Threading.Thread.Sleep(1500);
                    try { ActivateRace(driver, format); } catch { }
                }
            }
            return new List<ParticipantRecord>();
        }

        private List<ParticipantRecord> ParseFormatInternal(IWebDriver driver, string format)
        {
            if (format != "default")
            {
                if (!ActivateRace(driver, format))
                {
                    Console.WriteLine($"  Не удалось активировать заезд '{format}', пропускаем.");
                    return new List<ParticipantRecord>();
                }
            }

            var wait = new WebDriverWait(driver, TimeSpan.FromSeconds(20));
            try
            {
                wait.Until(d => d.FindElements(By.CssSelector("table")).Any(t =>
                {
                    try
                    {
                        var headers = t.FindElements(By.CssSelector("thead th, tr:first-child td"))
                                       .Select(th =>
                                       {
                                           try { return th.Text.ToLowerInvariant(); }
                                           catch (StaleElementReferenceException) { return ""; }
                                       }).ToList();
                        return headers.Any(h => h.Contains("время") || h.Contains("time"));
                    }
                    catch (StaleElementReferenceException) { return false; }
                }));
            }
            catch (WebDriverTimeoutException)
            {
                Console.WriteLine($"  Таблица с 'Время' не появилась для '{format}'.");
                return new List<ParticipantRecord>();
            }

            ScrollToLoadAllRows(driver);

            var records = new List<ParticipantRecord>();

            var tables = driver.FindElements(By.CssSelector("table"));
            foreach (var table in tables)
            {
                List<IWebElement> allRows;
                try { allRows = table.FindElements(By.CssSelector("tr")).ToList(); }
                catch (StaleElementReferenceException) { throw; }

                if (allRows.Count == 0) continue;

                IWebElement headerRow = null;
                int headerRowIndex = -1;
                for (int i = 0; i < Math.Min(allRows.Count, 5); i++)
                {
                    List<IWebElement> cells;
                    try { cells = allRows[i].FindElements(By.CssSelector("th, td")).ToList(); }
                    catch (StaleElementReferenceException) { throw; }

                    var texts = new List<string>();
                    foreach (var c in cells)
                    {
                        try { texts.Add(c.Text.Trim().ToLowerInvariant()); }
                        catch (StaleElementReferenceException) { throw; }
                    }

                    if (texts.Any(t => t.Contains("время") || t.Contains("time")))
                    {
                        headerRow = allRows[i];
                        headerRowIndex = i;
                        break;
                    }
                }
                if (headerRow == null) continue;

                List<IWebElement> headerCells;
                try { headerCells = headerRow.FindElements(By.CssSelector("th, td")).ToList(); }
                catch (StaleElementReferenceException) { throw; }

                var headers = new List<string>();
                foreach (var c in headerCells)
                {
                    try { headers.Add(c.Text.Trim().ToLowerInvariant()); }
                    catch (StaleElementReferenceException) { throw; }
                }

                // ★ Отладочный вывод заголовков — полезно, если структура снова изменится
                Console.WriteLine($"    Заголовки ({format}): {string.Join(" | ", headers)}");

                int idxBib = headers.FindIndex(h => h.Contains("№") || h.Contains("bib") || h.Contains("номер"));
                int idxName = headers.FindIndex(h => h.Contains("фамилия") || h.Contains("имя") || h.Contains("name"));
                int idxGender = headers.FindIndex(h => h.Contains("пол") || h.Contains("gender") || h.Contains("sex"));
                int idxTime = headers.FindIndex(h => h.Contains("время") || h.Contains("time"));
                int idxCategory = headers.FindIndex(h => h.Contains("кат") || h.Contains("category") || h.Contains("группа"));

                // ★ Поиск клуба: только точные заголовки, с исключением город/страна/регион
                int idxClub = FindClubIndex(headers);

                if (idxTime == -1) continue;

                for (int r = headerRowIndex + 1; r < allRows.Count; r++)
                {
                    List<IWebElement> cells;
                    try { cells = allRows[r].FindElements(By.CssSelector("td")).ToList(); }
                    catch (StaleElementReferenceException) { throw; }

                    if (cells.Count <= idxTime) continue;

                    string rawTime, bib, fullName, gText, catText, clubText;

                    try
                    {
                        rawTime = cells[idxTime].Text.Trim();
                        bib = idxBib >= 0 && idxBib < cells.Count ? cells[idxBib].Text.Trim() : "";
                        fullName = idxName >= 0 && idxName < cells.Count ? cells[idxName].Text.Trim() : "";
                        gText = idxGender >= 0 && idxGender < cells.Count ? cells[idxGender].Text.Trim() : "";
                        catText = idxCategory >= 0 && idxCategory < cells.Count ? cells[idxCategory].Text.Trim() : "";
                        clubText = idxClub >= 0 && idxClub < cells.Count ? cells[idxClub].Text.Trim() : "";
                    }
                    catch (StaleElementReferenceException) { throw; }

                    if (string.IsNullOrEmpty(rawTime)) continue;

                    fullName = NormalizeName(fullName);

                    string gender = "";
                    if (gText.Contains("Муж") || gText == "М" || gText.Equals("M", StringComparison.OrdinalIgnoreCase))
                        gender = "М";
                    else if (gText.Contains("Жен") || gText == "Ж" || gText.Equals("F", StringComparison.OrdinalIgnoreCase) ||
                             gText.Equals("W", StringComparison.OrdinalIgnoreCase))
                        gender = "Ж";

                    string category = catText;

                    string club = "";
                    if (!string.IsNullOrEmpty(clubText))
                        club = LineBreakRegex.Split(clubText).FirstOrDefault()?.Trim() ?? "";

                    string status = "finished";
                    string time = "";
                    string upperTime = rawTime.ToUpperInvariant();

                    bool isDnf =
                        upperTime.Contains("DNF") ||
                        upperTime.Contains("СОШ") ||
                        upperTime.Contains("СОШЕЛ") ||
                        upperTime.Contains("СОШЁЛ") ||
                        upperTime.Contains("НЕ ФИНИШ") ||
                        upperTime.Contains("СНЯТ");

                    bool isDns =
                        upperTime.Contains("DNS") ||
                        upperTime.Contains("НЕ СТАРТ") ||
                        upperTime.Contains("NOT START");

                    bool isDsq =
                        upperTime.Contains("DSQ") ||
                        upperTime.Contains("ДИСКВАЛ");

                    if (isDnf) status = "DNF";
                    else if (isDns) status = "DNS";
                    else if (isDsq) status = "DSQ";
                    else if (Regex.IsMatch(rawTime, @"\d"))
                        time = NormalizeTime(rawTime);
                    else
                        status = "DNS";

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

                    records.Add(new ParticipantRecord
                    {
                        Number = bib,
                        FirstName = firstName,
                        LastName = lastName,
                        OfficialTime = status == "finished" ? time : "",
                        Status = status,
                        Format = format,
                        Gender = gender,
                        Category = category,
                        Club = club,
                        Place = ""
                    });
                }
            }

            return records;
        }

        // ---------------------------------------------------------------
        //  ★ Поиск индекса колонки клуба
        // ---------------------------------------------------------------

        private static int FindClubIndex(List<string> headers)
        {
            for (int i = 0; i < headers.Count; i++)
            {
                string h = headers[i];
                if (string.IsNullOrWhiteSpace(h)) continue;

                // Исключаем города, страны, регионы
                bool isNonClub = NonClubHeaderKeywords.Any(k => h.Contains(k));
                if (isNonClub) continue;

                // Точное совпадение или "клуб ...", "клуб: ...", "club ...", "team ..."
                foreach (var word in ClubHeaderExact)
                {
                    if (h == word) return i;
                    if (h.StartsWith(word + " ")) return i;
                    if (h.StartsWith(word + ":")) return i;
                    if (h.StartsWith(word + ".")) return i;
                    if (h.StartsWith(word + " (")) return i;
                }
            }
            return -1;
        }

        // ---------------------------------------------------------------
        //  Сбор всех записей
        // ---------------------------------------------------------------

        public List<ParticipantRecord> CollectAllRecords(IWebDriver driver)
        {
            var allRecords = new List<ParticipantRecord>();
            var formats = GetAvailableFormats(driver);

            Console.WriteLine($"Найдено заездов: {formats.Count}");

            foreach (var format in formats)
            {
                Console.WriteLine($"Парсим заезд: {format}");
                try
                {
                    var records = ParseFormat(driver, format);
                    Console.WriteLine($"  Загружено записей: {records.Count}");
                    allRecords.AddRange(records);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"  Ошибка при парсинге '{format}': {ex.Message}");
                }
            }

            return allRecords;
        }

        public Dictionary<string, string> GetRaceNames(IWebDriver driver)
        {
            var dict = new Dictionary<string, string>();
            foreach (var f in GetAvailableFormats(driver))
                dict[f] = f;
            return dict;
        }

        // ---------------------------------------------------------------
        //  Переключение заезда
        // ---------------------------------------------------------------

        private bool ActivateRace(IWebDriver driver, string raceName)
        {
            try
            {
                var links = driver.FindElements(By.CssSelector("a[href*='race='], a[href*='cat=']"));
                var targetLink = links.FirstOrDefault(l => TextMatchesRace(GetTextSafe(l), raceName));
                if (targetLink != null)
                {
                    ClickElement(driver, targetLink);
                    System.Threading.Thread.Sleep(1500);
                    return true;
                }

                var exact = driver.FindElements(By.XPath($"//*[normalize-space(.)='{raceName}']"));
                var targetExact = exact
                    .Where(e => { try { return e.Displayed && e.Enabled; } catch { return false; } })
                    .OrderBy(GetClickPriority)
                    .FirstOrDefault();
                if (targetExact != null)
                {
                    ClickElement(driver, targetExact);
                    System.Threading.Thread.Sleep(1500);
                    return true;
                }

                var candidates = driver.FindElements(By.CssSelector("a, button, [role='tab'], span, div"));
                var targetSuffix = candidates
                    .Where(e => { try { return e.Displayed && e.Enabled; } catch { return false; } })
                    .FirstOrDefault(e => TextMatchesRace(GetTextSafe(e), raceName));
                if (targetSuffix != null)
                {
                    ClickElement(driver, targetSuffix);
                    System.Threading.Thread.Sleep(1500);
                    return true;
                }

                string currentUrl = driver.Url;
                if (!currentUrl.Contains("race="))
                {
                    string separator = currentUrl.Contains("?") ? "&" : "?";
                    string newUrl = $"{currentUrl}{separator}race={Uri.EscapeDataString(raceName)}";
                    driver.Navigate().GoToUrl(newUrl);
                    System.Threading.Thread.Sleep(2000);
                    return true;
                }

                return false;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"  Ошибка активации заезда '{raceName}': {ex.Message}");
                return false;
            }
        }

        // ---------------------------------------------------------------
        //  Вспомогательные для ActivateRace
        // ---------------------------------------------------------------

        private static string GetTextSafe(IWebElement el)
        {
            try { return el.Text?.Trim() ?? ""; }
            catch { return ""; }
        }

        private static int GetClickPriority(IWebElement el)
        {
            try
            {
                string tag = el.TagName?.ToLowerInvariant() ?? "";
                if (tag == "a" || tag == "button") return 0;
                string role = el.GetAttribute("role") ?? "";
                if (role == "tab") return 0;
                return 1;
            }
            catch { return 1; }
        }

        private static void ClickElement(IWebDriver driver, IWebElement el)
        {
            try { el.Click(); return; } catch { }
            try { ((IJavaScriptExecutor)driver).ExecuteScript("arguments[0].click();", el); return; } catch { }

            try
            {
                var parent = el.FindElement(By.XPath(".."));
                if (parent != null)
                {
                    try { parent.Click(); return; } catch { }
                    ((IJavaScriptExecutor)driver).ExecuteScript("arguments[0].click();", parent);
                }
            }
            catch { }
        }

        private static bool TextMatchesRace(string text, string raceName)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            string t = text.Trim();

            if (string.Equals(t, raceName, StringComparison.OrdinalIgnoreCase))
                return true;

            if (t.StartsWith(raceName + " ", StringComparison.OrdinalIgnoreCase))
            {
                if (t.Length > raceName.Length + 1)
                {
                    char next = t[raceName.Length + 1];
                    if (next == '(' || next == '[' || next == '-' || next == '–' || next == '—' ||
                        next == '/' || char.IsLetter(next))
                        return true;
                }
                else return true;
            }

            return false;
        }

        // ---------------------------------------------------------------
        //  Прокрутка
        // ---------------------------------------------------------------

        private void ScrollToLoadAllRows(IWebDriver driver)
        {
            var js = (IJavaScriptExecutor)driver;

            try
            {
                var selects = driver.FindElements(By.CssSelector("select"));
                foreach (var sel in selects)
                {
                    var options = sel.FindElements(By.CssSelector("option"));
                    if (options.Count > 0)
                    {
                        var maxOption = options
                            .Select(o => new { Option = o, Text = o.Text.Trim() })
                            .Where(x => Regex.IsMatch(x.Text, @"\d+") || x.Text.ToLower().Contains("all"))
                            .OrderByDescending(x =>
                            {
                                if (x.Text.ToLower().Contains("all")) return int.MaxValue;
                                var m = Regex.Match(x.Text, @"\d+");
                                return m.Success ? int.Parse(m.Value) : 0;
                            })
                            .FirstOrDefault();
                        if (maxOption != null)
                        {
                            maxOption.Option.Click();
                            System.Threading.Thread.Sleep(1000);
                            break;
                        }
                    }
                }
            }
            catch { }

            int lastCount = 0;
            int stableIterations = 0;
            const int maxStable = 5;
            const int maxIterations = 100;
            int iteration = 0;

            while (stableIterations < maxStable && iteration < maxIterations)
            {
                iteration++;

                int currentCount;
                try { currentCount = driver.FindElements(By.CssSelector("tbody tr")).Count; }
                catch { currentCount = lastCount; }

                if (currentCount == lastCount) stableIterations++;
                else stableIterations = 0;

                if (currentCount > lastCount)
                    Console.WriteLine($"    Загружено строк: {currentCount}");
                lastCount = currentCount;

                try { js.ExecuteScript("window.scrollTo(0, document.body.scrollHeight);"); } catch { }

                try
                {
                    var rows = driver.FindElements(By.CssSelector("tbody tr"));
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
                }
                catch { }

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
        //  Нормализация
        // ---------------------------------------------------------------

        private static string NormalizeName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "";

            var sb = new StringBuilder(name.Length);
            bool capitalizeNext = true;

            foreach (char c in name)
            {
                if (char.IsWhiteSpace(c) || c == '-' || c == '(')
                {
                    sb.Append(c);
                    capitalizeNext = true;
                }
                else if (char.IsLetter(c))
                {
                    sb.Append(capitalizeNext ? char.ToUpperInvariant(c) : char.ToLowerInvariant(c));
                    capitalizeNext = false;
                }
                else
                {
                    sb.Append(c);
                    capitalizeNext = false;
                }
            }
            return sb.ToString();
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
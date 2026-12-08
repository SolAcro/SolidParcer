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
    public class FatracingPageParserService : IPageParserService
    {
        // ---------------------------------------------------------------
        //  Метаданные
        // ---------------------------------------------------------------

        public string ExtractEventTitle(IWebDriver driver)
        {
            try
            {
                var h1 = driver.FindElement(By.CssSelector("h1"));
                string title = h1.Text.Trim();
                if (!string.IsNullOrEmpty(title))
                    return title;

                string pageTitle = driver.Title;
                if (!string.IsNullOrEmpty(pageTitle))
                {
                    var parts = pageTitle.Split(new[] { " — " }, StringSplitOptions.None);
                    if (parts.Length > 0)
                        return parts[0].Trim();
                }
            }
            catch { }
            return null;
        }

        public string ExtractEventDate(IWebDriver driver)
        {
            try
            {
                var kicker = driver.FindElements(By.CssSelector("div.card__kicker")).FirstOrDefault();
                if (kicker != null)
                {
                    string text = kicker.Text.Trim();
                    if (!string.IsNullOrEmpty(text))
                        return text;
                }

                var scripts = driver.FindElements(By.CssSelector("script[type='application/ld+json']"));
                foreach (var script in scripts)
                {
                    string json = script.GetAttribute("innerHTML");
                    if (json.Contains("\"@type\":\"SportsEvent\""))
                    {
                        var match = Regex.Match(json, @"""startDate"":""(\d{4}-\d{2}-\d{2})""");
                        if (match.Success && DateTime.TryParse(match.Groups[1].Value, out var dt))
                            return dt.ToString("dd.MM.yyyy");
                    }
                }

                string body = driver.FindElement(By.TagName("body")).Text;
                var dateMatch = Regex.Match(body, @"\b\d{2}\.\d{2}\.\d{4}\b");
                if (dateMatch.Success)
                    return dateMatch.Value;
            }
            catch { }
            return null;
        }

        // ---------------------------------------------------------------
        //  Форматы (табы)
        // ---------------------------------------------------------------

        public List<string> GetAvailableFormats(IWebDriver driver)
        {
            var formats = new List<string>();
            try
            {
                var tabs = driver.FindElements(By.CssSelector("[data-event-protocol-race-tab]"));
                foreach (var tab in tabs)
                {
                    string text = tab.Text.Trim();
                    if (!string.IsNullOrEmpty(text) && !formats.Contains(text))
                        formats.Add(text);
                }
            }
            catch { }
            return formats;
        }

        public List<ParticipantRecord> ParseFormat(IWebDriver driver, string format)
        {
            if (!ActivateTabByTitle(driver, format))
            {
                Console.WriteLine($"  Таб с названием '{format}' не найден.");
                return new List<ParticipantRecord>();
            }
            return ParseActivePane(driver, format);
        }

        // ---------------------------------------------------------------
        //  Сбор всех заездов
        // ---------------------------------------------------------------

        public List<ParticipantRecord> CollectAllRecords(IWebDriver driver)
        {
            var allRecords = new List<ParticipantRecord>();

            var tabs = driver.FindElements(By.CssSelector("[data-event-protocol-race-tab]"));
            var tabIds = tabs.Select(t => t.GetAttribute("data-event-protocol-race-tab"))
                             .Where(id => !string.IsNullOrEmpty(id))
                             .ToList();

            Console.WriteLine($"Найдено заездов: {tabIds.Count}");

            foreach (var raceId in tabIds)
            {
                if (!ActivateTabById(driver, raceId))
                {
                    Console.WriteLine($"  Не удалось активировать таб {raceId}, пропускаем.");
                    continue;
                }

                string format = ReadActivePaneTitle(driver, raceId);
                if (string.IsNullOrEmpty(format))
                {
                    Console.WriteLine($"  Не удалось прочитать заголовок для заезда {raceId}, пропускаем.");
                    continue;
                }

                Console.WriteLine($"Парсим заезд: {format} (id={raceId})");
                var records = ParseActivePane(driver, format);
                Console.WriteLine($"  Загружено записей: {records.Count}");
                allRecords.AddRange(records);
            }

            return allRecords;
        }

        public Dictionary<string, string> GetRaceNames(IWebDriver driver)
        {
            var dict = new Dictionary<string, string>();
            try
            {
                var tabs = driver.FindElements(By.CssSelector("[data-event-protocol-race-tab]"));
                foreach (var tab in tabs)
                {
                    string raceId = tab.GetAttribute("data-event-protocol-race-tab");
                    string text = tab.Text.Trim();
                    if (!string.IsNullOrEmpty(raceId) && !string.IsNullOrEmpty(text))
                        dict[text] = text;
                }
            }
            catch { }
            return dict;
        }

        // ---------------------------------------------------------------
        //  Работа с табами
        // ---------------------------------------------------------------

        private bool ActivateTabByTitle(IWebDriver driver, string title)
        {
            var tabs = driver.FindElements(By.CssSelector("[data-event-protocol-race-tab]"));
            var target = tabs.FirstOrDefault(t =>
                t.Text.Trim().Equals(title, StringComparison.OrdinalIgnoreCase));
            if (target == null) return false;

            string raceId = target.GetAttribute("data-event-protocol-race-tab");
            return ActivateTabById(driver, raceId);
        }

        private bool ActivateTabById(IWebDriver driver, string raceId)
        {
            try
            {
                var tab = driver.FindElements(By.CssSelector($"[data-event-protocol-race-tab='{raceId}']"))
                                .FirstOrDefault();
                if (tab == null) return false;

                try { tab.Click(); }
                catch { ((IJavaScriptExecutor)driver).ExecuteScript("arguments[0].click();", tab); }

                var wait = new WebDriverWait(driver, TimeSpan.FromSeconds(10));
                wait.Until(d =>
                {
                    var panes = d.FindElements(By.CssSelector($"div[data-event-protocol-race='{raceId}']"));
                    if (panes.Count == 0) return false;
                    string cls = panes[0].GetAttribute("class") ?? "";
                    return cls.Contains("is-active");
                });

                return true;
            }
            catch (WebDriverTimeoutException)
            {
                Console.WriteLine($"  Таймаут ожидания активации таба {raceId}.");
                return false;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"  Ошибка активации таба {raceId}: {ex.Message}");
                return false;
            }
        }

        private string ReadActivePaneTitle(IWebDriver driver, string raceId)
        {
            try
            {
                var pane = driver.FindElements(By.CssSelector($"div[data-event-protocol-race='{raceId}']"))
                                 .FirstOrDefault();
                if (pane == null) return null;

                var titleEl = pane.FindElements(By.CssSelector(".protocol__table-title")).FirstOrDefault();
                return titleEl?.Text.Trim();
            }
            catch { return null; }
        }

        // ---------------------------------------------------------------
        //  Парсинг активной панели
        // ---------------------------------------------------------------

        private List<ParticipantRecord> ParseActivePane(IWebDriver driver, string format)
        {
            var records = new List<ParticipantRecord>();

            var panes = driver.FindElements(By.CssSelector("div[data-event-protocol-race]"));
            IWebElement activePane = panes.FirstOrDefault(p =>
                (p.GetAttribute("class") ?? "").Contains("is-active"));

            if (activePane == null)
            {
                Console.WriteLine($"  Активная панель не найдена для '{format}'.");
                return records;
            }

            // Пол из названия заезда (Пары Ж / Пары М)
            string genderFromFormat = "";
            string upperFormat = format.ToUpperInvariant();
            if (upperFormat.Contains("ПАРЫ Ж"))
                genderFromFormat = "Ж";
            else if (upperFormat.Contains("ПАРЫ М") && !upperFormat.Contains("МИКС"))
                genderFromFormat = "М";

            var rows = activePane.FindElements(By.CssSelector("tr[data-event-protocol-row]"));
            foreach (var row in rows)
            {
                try
                {
                    string number = row.FindElements(By.CssSelector(".protocol-col--bib"))
                                       .FirstOrDefault()?.Text.Trim() ?? "";

                    // ★ Нормализуем регистр ДО разбиения на фамилию/имя
                    string fullName = row.FindElements(By.CssSelector(".protocol-col--name a"))
                                         .FirstOrDefault()?.Text.Trim() ?? "";
                    fullName = NormalizeName(fullName);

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

                    // Пол
                    string gender = "";
                    string dataGender = row.GetAttribute("data-gender")?.Trim() ?? "";
                    if (!string.IsNullOrEmpty(dataGender))
                        gender = dataGender;
                    else
                    {
                        string cellGender = row.FindElements(By.CssSelector(".protocol-col--gender"))
                                               .FirstOrDefault()?.Text.Trim() ?? "";
                        if (cellGender == "М" || cellGender == "Ж")
                            gender = cellGender;
                    }
                    if (string.IsNullOrEmpty(gender) && !string.IsNullOrEmpty(genderFromFormat))
                        gender = genderFromFormat;

                    // Категория
                    string category = row.FindElements(By.CssSelector(".protocol-col--category"))
                                         .FirstOrDefault()?.Text.Trim() ?? "";
                    if (string.IsNullOrEmpty(category))
                    {
                        string dataCategory = row.GetAttribute("data-age-category")?.Trim() ?? "";
                        if (!string.IsNullOrEmpty(dataCategory))
                            category = dataCategory;
                    }

                    // Время
                    string rawTime = row.FindElements(By.CssSelector(".protocol-col--time"))
                                        .FirstOrDefault()?.Text.Trim() ?? "";

                    string status = "finished";
                    string time = "";
                    string upperTime = rawTime.ToUpperInvariant();
                    if (upperTime == "DNF" || upperTime == "DNS" || upperTime == "DSQ")
                    {
                        status = upperTime;
                    }
                    else if (!string.IsNullOrEmpty(rawTime))
                    {
                        time = NormalizeTime(rawTime);
                    }
                    else
                    {
                        status = "DNS";
                    }

                    records.Add(new ParticipantRecord
                    {
                        Number = number,
                        FirstName = firstName,
                        LastName = lastName,
                        OfficialTime = time,
                        Status = status,
                        Format = format,
                        Gender = gender,
                        Category = category,
                        Place = ""
                    });
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"  Ошибка разбора строки в '{format}': {ex.Message}");
                }
            }

            return records;
        }

        // ---------------------------------------------------------------
        //  ★ Нормализация регистра ФИО
        // ---------------------------------------------------------------

        /// <summary>
        /// Приводит ФИО к виду «Фамилия Имя» с заглавной первой буквой каждого слова.
        /// "РОГАНОВ СЕРГЕЙ"  → "Роганов Сергей"
        /// "коротун владимир" → "Коротун Владимир"
        /// "Розанов Дмитрий"  → "Розанов Дмитрий"
        /// "Zadorina Liza"    → "Zadorina Liza"
        /// "Александр В."     → "Александр В."
        /// "VICKY (VASILIKI)" → "Vicky (Vasiliki)"
        /// "Роганов-Сергей"   → "Роганов-Сергей"
        /// </summary>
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
                    // цифры, точки, запятые, ) и пр. — оставляем как есть
                    sb.Append(c);
                    capitalizeNext = false;
                }
            }

            return sb.ToString();
        }

        // ---------------------------------------------------------------
        //  Время
        // ---------------------------------------------------------------

        private string NormalizeTime(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";

            string cleaned = raw.Trim();
            var parts = cleaned.Split(':');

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
                else
                {
                    seconds = seconds.PadLeft(2, '0');
                }

                return $"{hours}:{minutes}:{seconds}.{ms}";
            }

            if (parts.Length == 2)
                return $"00:{parts[0].PadLeft(2, '0')}:{parts[1].PadLeft(2, '0')}.00";

            return cleaned;
        }
    }
}
using OpenQA.Selenium;
using SolidParcer.Interfaces;
using SolidParcer.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace SolidParcer.Services
{
    public class GranFondoTTTPageParserService : IPageParserService
    {
        // ★ Важно: содержит "команд" → CalculatePlaces не будет
        //   пересчитывать места по времени (у всей команды одно время!)
        private const string TeamFormat = "Командная гонка";

        // ---------------------------------------------------------------
        //  Метаданные
        // ---------------------------------------------------------------

        public string ExtractEventTitle(IWebDriver driver)
        {
            try
            {
                string title = driver.Title?.Trim() ?? "";
                title = Regex.Replace(title, @"^Результаты:\s*", "", RegexOptions.IgnoreCase);
                return title;
            }
            catch { return null; }
        }

        public string ExtractEventDate(IWebDriver driver)
        {
            try
            {
                string title = driver.Title ?? "";
                var m = Regex.Match(title, @"(\d{1,2})\s+([а-яА-Я]+)\s+(\d{4})");
                if (m.Success)
                {
                    string[] months = { "января","февраля","марта","апреля","мая","июня",
                                        "июля","августа","сентября","октября","ноября","декабря" };
                    int idx = Array.IndexOf(months, m.Groups[2].Value.ToLowerInvariant());
                    if (idx >= 0)
                        return $"{m.Groups[1].Value.PadLeft(2, '0')}.{(idx + 1):D2}.{m.Groups[3].Value}";
                }
            }
            catch { }
            return null;
        }

        public List<string> GetAvailableFormats(IWebDriver driver)
            => new List<string> { TeamFormat };

        // ---------------------------------------------------------------
        //  Парсинг — по DOM (а не по body.Text)
        // ---------------------------------------------------------------

        public List<ParticipantRecord> ParseFormat(IWebDriver driver, string format)
        {
            var records = new List<ParticipantRecord>();

            try
            {
                var h3Elements = driver.FindElements(By.CssSelector("h3"));
                foreach (var h3 in h3Elements)
                {
                    string h3Text;
                    try { h3Text = h3.Text?.Trim() ?? ""; } catch { continue; }

                    // Определяем пол по заголовку секции
                    string gender;
                    if (h3Text.Contains("Мужчины")) gender = "М";
                    else if (h3Text.Contains("Женщины")) gender = "Ж";
                    else continue; // "Лента новостей" и прочие h3 игнорируем

                    // Ищем следующий div.news-list после h3
                    IWebElement newsList = null;
                    try
                    {
                        newsList = (IWebElement)((IJavaScriptExecutor)driver).ExecuteScript(
                            "var el = arguments[0].nextElementSibling; " +
                            "while (el && !(el.classList && el.classList.contains('news-list'))) " +
                            "  el = el.nextElementSibling; " +
                            "return el;", h3);
                    }
                    catch { }

                    if (newsList == null)
                    {
                        Console.WriteLine($"  Не найден div.news-list после h3 '{h3Text}'");
                        continue;
                    }

                    List<IWebElement> rows;
                    try { rows = newsList.FindElements(By.CssSelector("table tbody tr")).ToList(); }
                    catch { continue; }

                    foreach (var row in rows)
                    {
                        try
                        {
                            var cells = row.FindElements(By.CssSelector("td")).ToList();
                            if (cells.Count < 3) continue;

                            string place = cells[0].Text?.Trim() ?? "";
                            if (string.IsNullOrEmpty(place)) continue;

                            var divs = cells[1].FindElements(By.CssSelector("div")).ToList();
                            string teamName = divs.Count >= 1 ? divs[0].Text?.Trim() ?? "" : "";
                            string members = divs.Count >= 2 ? divs[1].Text?.Trim() ?? "" : "";

                            string timeRaw = cells[2].Text?.Trim() ?? "";

                            var participants = members
                                .Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries)
                                .Select(s => s.Trim())
                                .Where(s => !string.IsNullOrEmpty(s))
                                .ToList();

                            if (participants.Count == 0)
                            {
                                // Нет состава — только название команды
                                records.Add(new ParticipantRecord
                                {
                                    Number = "",
                                    FirstName = "",
                                    LastName = "",
                                    OfficialTime = NormalizeTime(timeRaw),
                                    Status = "finished",
                                    Gender = gender,
                                    Category = gender == "М" ? "Мужчины" : "Женщины",
                                    Club = teamName,
                                    Format = TeamFormat,
                                    Place = place
                                });
                                continue;
                            }

                            foreach (var p in participants)
                            {
                                string lastName = "", firstName = "";
                                var parts = p.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                                if (parts.Length >= 2)
                                {
                                    lastName = parts[0];
                                    firstName = string.Join(" ", parts.Skip(1));
                                }
                                else if (parts.Length == 1)
                                {
                                    firstName = parts[0];
                                }

                                records.Add(new ParticipantRecord
                                {
                                    Number = "",
                                    FirstName = firstName,
                                    LastName = lastName,
                                    OfficialTime = NormalizeTime(timeRaw),
                                    Status = "finished",
                                    Gender = gender,
                                    Category = gender == "М" ? "Мужчины" : "Женщины",
                                    Club = teamName,
                                    Format = TeamFormat,
                                    Place = place
                                });
                            }
                        }
                        catch (StaleElementReferenceException) { }
                        catch (Exception ex)
                        {
                            Console.WriteLine($"  Ошибка разбора строки: {ex.Message}");
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"  Ошибка парсинга: {ex.Message}");
            }

            Console.WriteLine($"  Записей собрано: {records.Count}");
            return records;
        }

        public List<ParticipantRecord> CollectAllRecords(IWebDriver driver)
            => ParseFormat(driver, TeamFormat);

        public Dictionary<string, string> GetRaceNames(IWebDriver driver)
            => new Dictionary<string, string> { { TeamFormat, "TTT" } };

        // ---------------------------------------------------------------
        //  Время "29:08.9" → "00:29:08.90"
        // ---------------------------------------------------------------

        private string NormalizeTime(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            raw = raw.Replace(',', '.');
            var m = Regex.Match(raw.Trim(), @"^(\d{1,2}):(\d{2})(?:\.(\d{1,3}))?$");
            if (m.Success)
            {
                string min = m.Groups[1].Value.PadLeft(2, '0');
                string sec = m.Groups[2].Value.PadLeft(2, '0');
                string ms = m.Groups[3].Success
                    ? m.Groups[3].Value.PadRight(2, '0').Substring(0, 2)
                    : "00";
                return $"00:{min}:{sec}.{ms}";
            }
            return raw.Trim();
        }
    }
}
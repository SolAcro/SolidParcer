using OpenQA.Selenium;
using SolidParcer.Interfaces;
using SolidParcer.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SolidParcer.Services
{
    public class EntriesCoZaPageParserService : IPageParserService
    {
        // ---------------------------------------------------------------
        //  Метаданные
        // ---------------------------------------------------------------

        public string ExtractEventTitle(IWebDriver driver)
        {
            try
            {
                string body = driver.FindElement(By.TagName("body")).Text;
                var m = Regex.Match(body, @"Results For:\s*(.+?)\s*\d+\s+item\(s\)", RegexOptions.IgnoreCase);
                if (m.Success)
                {
                    string full = m.Groups[1].Value.Trim();
                    full = Regex.Replace(full, @"^[A-Za-z]{3}\s+\d{1,2}/\d{1,2}/\d{4}\s+", "");
                    return full;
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
                var m = Regex.Match(body, @"(Mon|Tue|Wed|Thu|Fri|Sat|Sun)\s+(\d{1,2})/(\d{1,2})/(\d{4})", RegexOptions.IgnoreCase);
                if (m.Success)
                {
                    string dd = m.Groups[2].Value.PadLeft(2, '0');
                    string mm = m.Groups[3].Value.PadLeft(2, '0');
                    string yyyy = m.Groups[4].Value;
                    return $"{dd}.{mm}.{yyyy}";
                }
            }
            catch { }
            return null;
        }

        public List<string> GetAvailableFormats(IWebDriver driver)
        {
            return new List<string> { "default" };
        }

        // ---------------------------------------------------------------
        //  Парсинг всех страниц
        // ---------------------------------------------------------------

        public List<ParticipantRecord> ParseFormat(IWebDriver driver, string format)
        {
            var allRecords = new List<ParticipantRecord>();
            string baseUrl = driver.Url;
            int page = 1;
            const int maxPages = 500; // защита от бесконечного цикла

            while (page <= maxPages)
            {
                Console.WriteLine($"  Страница {page}...");

                // Формируем URL с &page=N
                string pageUrl = BuildUrlWithPage(baseUrl, page);

                if (driver.Url != pageUrl)
                {
                    driver.Navigate().GoToUrl(pageUrl);
                    System.Threading.Thread.Sleep(1500); // даём странице загрузиться
                }

                var pageRecords = ParseCurrentPage(driver);
                Console.WriteLine($"    Записей: {pageRecords.Count}");

                if (pageRecords.Count == 0)
                {
                    Console.WriteLine("    Пустая страница — завершаем.");
                    break;
                }

                allRecords.AddRange(pageRecords);
                page++;
            }

            Console.WriteLine($"  Всего собрано записей: {allRecords.Count}");
            return allRecords;
        }

        public List<ParticipantRecord> CollectAllRecords(IWebDriver driver)
        {
            return ParseFormat(driver, "default");
        }

        public Dictionary<string, string> GetRaceNames(IWebDriver driver)
        {
            string title = ExtractEventTitle(driver) ?? "Results";
            return new Dictionary<string, string> { { "default", title } };
        }

        // ---------------------------------------------------------------
        //  Разбор одной страницы: JSON из HTML
        // ---------------------------------------------------------------

        private List<ParticipantRecord> ParseCurrentPage(IWebDriver driver)
        {
            var records = new List<ParticipantRecord>();

            string html = driver.PageSource;

            // Ищем вызов EResults.Init(
            string marker = "EResults.Init(";
            int pos = html.IndexOf(marker, StringComparison.Ordinal);
            if (pos < 0) return records;

            // Извлекаем сбалансированный JSON-объект
            int braceStart = html.IndexOf('{', pos + marker.Length);
            if (braceStart < 0) return records;

            int depth = 0;
            int braceEnd = -1;
            for (int i = braceStart; i < html.Length; i++)
            {
                char c = html[i];
                if (c == '{') depth++;
                else if (c == '}')
                {
                    depth--;
                    if (depth == 0)
                    {
                        braceEnd = i;
                        break;
                    }
                }
            }

            if (braceEnd < 0) return records;

            string json = html.Substring(braceStart, braceEnd - braceStart + 1);

            List<RawResult> rawList;
            try
            {
                var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
                var wrapper = JsonSerializer.Deserialize<ResultWrapper>(json, options);
                rawList = wrapper?.Results;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"    Ошибка десериализации: {ex.Message}");
                return records;
            }

            if (rawList == null) return records;

            foreach (var raw in rawList)
            {
                if (string.IsNullOrWhiteSpace(raw.NameAndTeam)) continue;

                // Имя: "ФАМИЛИЯ, Имя"
                string lastName = "", firstName = "";
                var commaIdx = raw.NameAndTeam.IndexOf(',');
                if (commaIdx > 0)
                {
                    lastName = raw.NameAndTeam.Substring(0, commaIdx).Trim();
                    firstName = raw.NameAndTeam.Substring(commaIdx + 1).Trim();
                }
                else
                {
                    var parts = raw.NameAndTeam.Split(' ');
                    if (parts.Length >= 2)
                    {
                        lastName = parts[0];
                        firstName = string.Join(" ", parts.Skip(1));
                    }
                    else firstName = raw.NameAndTeam;
                }

                // Время / статус
                string status = "finished";
                string time = "";
                string upperTime = (raw.RaceTime ?? "").ToUpperInvariant();
                if (upperTime.Contains("DNF")) status = "DNF";
                else if (upperTime.Contains("DNS")) status = "DNS";
                else if (upperTime.Contains("DSQ")) status = "DSQ";
                else if (!string.IsNullOrWhiteSpace(raw.RaceTime) && Regex.IsMatch(raw.RaceTime, @"\d"))
                    time = NormalizeTime(raw.RaceTime);
                else
                    status = "DNS";

                // Место
                string place = (raw.Overall ?? "").Split('/')[0].Trim();

                // Пол
                string gender = "";
                if (raw.Gender == "M") gender = "М";
                else if (raw.Gender == "F") gender = "Ж";

                // Возрастная группа
                string ageGroup = (raw.AgeGroup ?? "").Trim();

                records.Add(new ParticipantRecord
                {
                    Number = raw.RiderID?.ToString() ?? "",
                    FirstName = firstName,
                    LastName = lastName,
                    OfficialTime = time,
                    Status = status,
                    Gender = gender,
                    Category = ageGroup,
                    Club = "",
                    Format = "default",
                    Place = place
                });
            }

            return records;
        }

        // ---------------------------------------------------------------
        //  Вспомогательные
        // ---------------------------------------------------------------

        private string BuildUrlWithPage(string url, int page)
        {
            // Убираем существующий параметр page, если есть
            url = Regex.Replace(url, @"[&?]page=\d+", "", RegexOptions.IgnoreCase);

            string separator = url.Contains('?') ? "&" : "?";
            return $"{url}{separator}page={page}";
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

        // DTO
        private class ResultWrapper
        {
            public List<RawResult> Results { get; set; }
        }

        private class RawResult
        {
            public string NameAndTeam { get; set; }
            public int? RiderID { get; set; }
            public string RaceTime { get; set; }
            public string Overall { get; set; }
            public string Gender { get; set; }
            public string AgeGroup { get; set; }
        }
    }
}
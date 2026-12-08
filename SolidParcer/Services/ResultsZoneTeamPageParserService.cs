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
    public class ResultsZoneTeamPageParserService : IPageParserService
    {
        private const int WaitSeconds = 20;

        // ---------------------------------------------------------------
        //  Метаданные
        // ---------------------------------------------------------------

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
            string st = TryGetStartTimeViaJs(driver);
            if (!string.IsNullOrEmpty(st) && DateTime.TryParse(st, out var dt))
                return dt.ToString("dd.MM.yyyy");

            try
            {
                string currentUrl = driver.Url;
                if (currentUrl.Contains("/team_results"))
                {
                    string resultsUrl = currentUrl.Replace("/team_results", "/results");
                    driver.Navigate().GoToUrl(resultsUrl);
                    System.Threading.Thread.Sleep(1200);
                    st = TryGetStartTimeViaJs(driver);
                    try { driver.Navigate().GoToUrl(currentUrl); System.Threading.Thread.Sleep(400); } catch { }
                    if (!string.IsNullOrEmpty(st) && DateTime.TryParse(st, out var dt2))
                        return dt2.ToString("dd.MM.yyyy");
                }
            }
            catch { }

            try
            {
                string body = driver.FindElement(By.TagName("body")).Text;
                var m = Regex.Match(body, @"\b\d{2}\.\d{2}\.\d{4}\b");
                if (m.Success) return m.Value;
            }
            catch { }
            return null;
        }

        private string TryGetStartTimeViaJs(IWebDriver driver)
        {
            try
            {
                var js = (IJavaScriptExecutor)driver;
                return js.ExecuteScript(
                    "return (window.general && window.general.race && window.general.race.start_time) || null;")?.ToString();
            }
            catch { return null; }
        }

        public List<string> GetAvailableFormats(IWebDriver driver)
        {
            var result = new List<string>();
            foreach (var s in driver.FindElements(By.CssSelector("section.rz-report-section h2.rz-public-report-section-title")))
            {
                string text = s.Text.Trim();
                if (!string.IsNullOrEmpty(text)) result.Add(text);
            }
            return result;
        }

        public List<ParticipantRecord> ParseFormat(IWebDriver driver, string format)
            => new List<ParticipantRecord>();

        // ---------------------------------------------------------------
        //  Сбор
        // ---------------------------------------------------------------

        public List<ParticipantRecord> CollectAllRecords(IWebDriver driver)
        {
            var allRecords = new List<ParticipantRecord>();
            var teams = CollectTeams(driver);
            Console.WriteLine($"  Команд найдено: {teams.Count}");

            string raceId = ExtractRaceId(driver.Url);
            string baseUrl = ExtractBaseUrl(driver.Url);

            foreach (var team in teams)
            {
                Console.WriteLine($"  Команда: {team.Name} [{team.Section}] место {team.Rank}, время {team.TeamTime}");

                Dictionary<string, ParticipantExtra> enrichment = null;
                try
                {
                    enrichment = EnrichTeamMembers(driver, team, raceId, baseUrl);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"    Ошибка обогащения: {ex.Message}");
                }

                string teamGender = team.Section.Contains("Жен", StringComparison.OrdinalIgnoreCase) ? "Ж"
                                  : team.Section.Contains("Муж", StringComparison.OrdinalIgnoreCase) ? "М"
                                  : "";

                bool hasTime = !string.IsNullOrEmpty(team.TeamTime);
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                foreach (var memberName in team.Members)
                {
                    string normalized = NormalizeName(memberName);
                    if (string.IsNullOrEmpty(normalized)) continue;

                    var parts = normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    string lastName = "", firstName = "";
                    if (parts.Length >= 2)
                    {
                        lastName = parts[0];
                        firstName = string.Join(" ", parts.Skip(1));
                    }
                    else if (parts.Length == 1) firstName = parts[0];

                    string key = $"{lastName}|{firstName}".ToLowerInvariant();
                    if (!seen.Add(key)) continue;

                    string bib = "";
                    int? birthYear = null;

                    if (enrichment != null)
                    {
                        string lookupKey = normalized.ToLowerInvariant();
                        if (enrichment.TryGetValue(lookupKey, out var extra))
                        {
                            bib = extra.Bib;
                            birthYear = extra.BirthYear;
                        }
                    }

                    allRecords.Add(new ParticipantRecord
                    {
                        Number = bib,
                        FirstName = firstName,
                        LastName = lastName,
                        OfficialTime = hasTime ? team.TeamTime : "",
                        Status = hasTime ? "finished" : "DNS",
                        Gender = teamGender,
                        Category = team.Section,
                        Club = team.Name,
                        Format = team.Section,
                        Place = team.Rank,
                        BirthYear = birthYear
                    });
                }
            }

            Console.WriteLine($"  Итого записей: {allRecords.Count}");
            return allRecords;
        }

        public Dictionary<string, string> GetRaceNames(IWebDriver driver)
        {
            var result = new Dictionary<string, string>();
            foreach (var s in driver.FindElements(By.CssSelector("section.rz-report-section h2.rz-public-report-section-title")))
            {
                string text = s.Text.Trim();
                if (!string.IsNullOrEmpty(text)) result[text] = text;
            }
            return result;
        }

        // ---------------------------------------------------------------
        //  Обогащение bib + birthYear — 3 стратегии сопоставления
        // ---------------------------------------------------------------

        private Dictionary<string, ParticipantExtra> EnrichTeamMembers(
            IWebDriver driver, TeamInfo team, string raceId, string baseUrl)
        {
            var result = new Dictionary<string, ParticipantExtra>(StringComparer.OrdinalIgnoreCase);
            string originalUrl = driver.Url;

            // 1. Собираем URL'ы участников
            var urls = new List<string>();
            if (!string.IsNullOrEmpty(team.Url))
                urls.AddRange(CollectParticipantLinks(driver, team.Url));

            if (urls.Count == 0 && !string.IsNullOrEmpty(raceId) && !string.IsNullOrEmpty(baseUrl))
                urls.AddRange(CollectParticipantLinks(driver, $"{baseUrl}/races/{raceId}/results"));

            if (urls.Count == 0)
            {
                Console.WriteLine("    Ссылки на участников не найдены.");
                return result;
            }
            Console.WriteLine($"    Ссылок на участников: {urls.Count}");

            // 2. Посещаем каждую страницу участника
            var parsed = new List<(string Name, string Bib, int? BirthYear)>();
            foreach (var url in urls)
            {
                try
                {
                    driver.Navigate().GoToUrl(url);
                    System.Threading.Thread.Sleep(400);
                    var extra = ParseParticipantPage(driver);
                    if (!string.IsNullOrEmpty(extra.Name))
                        parsed.Add((extra.Name, extra.Bib, extra.BirthYear));
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"      Ошибка {url}: {ex.Message}");
                }
            }
            Console.WriteLine($"    Разобрано страниц: {parsed.Count}");

            // 3. Сопоставление — 3 стратегии
            var memberNorm = new List<string>();
            foreach (var m in team.Members)
                memberNorm.Add(NormalizeName(m).ToLowerInvariant());

            var matchedMember = new Dictionary<int, (string Bib, int? Year)>();
            var usedParticipant = new HashSet<int>();

            // Стратегия 1: точное совпадение ФИО
            for (int mi = 0; mi < memberNorm.Count; mi++)
            {
                if (matchedMember.ContainsKey(mi)) continue;
                for (int pi = 0; pi < parsed.Count; pi++)
                {
                    if (usedParticipant.Contains(pi)) continue;
                    if (NormalizeName(parsed[pi].Name).ToLowerInvariant() == memberNorm[mi])
                    {
                        usedParticipant.Add(pi);
                        matchedMember[mi] = (parsed[pi].Bib, parsed[pi].BirthYear);
                        break;
                    }
                }
            }

            // Стратегия 2: совпадение по фамилии (первому слову)
            for (int mi = 0; mi < memberNorm.Count; mi++)
            {
                if (matchedMember.ContainsKey(mi)) continue;
                var parts = memberNorm[mi].Split(' ');
                if (parts.Length == 0) continue;
                string lastName = parts[0];

                for (int pi = 0; pi < parsed.Count; pi++)
                {
                    if (usedParticipant.Contains(pi)) continue;
                    var pParts = NormalizeName(parsed[pi].Name).ToLowerInvariant().Split(' ');
                    if (pParts.Length >= 1 && pParts[0] == lastName)
                    {
                        usedParticipant.Add(pi);
                        matchedMember[mi] = (parsed[pi].Bib, parsed[pi].BirthYear);
                        break;
                    }
                }
            }

            // Стратегия 3: позиционное сопоставление, если количество совпадает
            if (team.Members.Count == parsed.Count)
            {
                for (int mi = 0; mi < memberNorm.Count; mi++)
                {
                    if (matchedMember.ContainsKey(mi)) continue;
                    for (int pi = 0; pi < parsed.Count; pi++)
                    {
                        if (usedParticipant.Contains(pi)) continue;
                        usedParticipant.Add(pi);
                        matchedMember[mi] = (parsed[pi].Bib, parsed[pi].BirthYear);
                        break;
                    }
                }
            }

            // 4. Собираем результат
            for (int mi = 0; mi < memberNorm.Count; mi++)
            {
                if (matchedMember.TryGetValue(mi, out var val))
                {
                    result[memberNorm[mi]] = new ParticipantExtra { Bib = val.Bib, BirthYear = val.Year };
                }
            }

            Console.WriteLine($"    Обогащено: {result.Count} / {team.Members.Count}");

            // 5. Диагностика
            if (result.Count < team.Members.Count)
            {
                Console.WriteLine("    Не сопоставлены:");
                for (int mi = 0; mi < memberNorm.Count; mi++)
                {
                    if (!result.ContainsKey(memberNorm[mi]))
                        Console.WriteLine($"      - '{memberNorm[mi]}'");
                }
                Console.WriteLine("    Найдено на страницах участников:");
                foreach (var p in parsed)
                    Console.WriteLine($"      - '{NormalizeName(p.Name)}' bib={p.Bib} year={p.BirthYear}");
            }

            try { driver.Navigate().GoToUrl(originalUrl); } catch { }
            return result;
        }

        private List<string> CollectParticipantLinks(IWebDriver driver, string url)
        {
            var result = new List<string>();
            try
            {
                driver.Navigate().GoToUrl(url);
                new WebDriverWait(driver, TimeSpan.FromSeconds(WaitSeconds))
                    .Until(d => d.FindElements(By.CssSelector("a[href*='/results/']")).Count > 0);
            }
            catch (WebDriverTimeoutException) { return result; }

            var links = driver.FindElements(By.CssSelector("a[href*='/results/']"));
            foreach (var a in links)
            {
                try
                {
                    string href = a.GetAttribute("href") ?? "";
                    if (string.IsNullOrEmpty(href)) continue;
                    if (!Regex.IsMatch(href, @"/results/\d+")) continue;
                    if (result.Contains(href)) continue;
                    result.Add(href);
                }
                catch (StaleElementReferenceException) { }
            }
            return result;
        }

        private ParticipantExtra ParseParticipantPage(IWebDriver driver)
        {
            var extra = new ParticipantExtra();
            try
            {
                // Имя — несколько попыток
                var h1 = driver.FindElements(By.CssSelector("h1")).FirstOrDefault();
                if (h1 != null) extra.Name = h1.Text?.Trim() ?? "";

                if (string.IsNullOrEmpty(extra.Name))
                {
                    var subj = driver.FindElements(By.CssSelector(".rz-public-report-subject, .rz-public-report-title")).FirstOrDefault();
                    if (subj != null) extra.Name = subj.Text?.Trim() ?? "";
                }

                if (string.IsNullOrEmpty(extra.Name))
                {
                    string title = driver.Title ?? "";
                    int sep = title.IndexOf("::");
                    if (sep > 0) extra.Name = title.Substring(0, sep).Trim();
                    else if (title.Contains("—"))
                        extra.Name = title.Split('—')[0].Trim();
                }

                string body = driver.FindElement(By.TagName("body")).Text;

                var mBib = Regex.Match(body, @"(?:Номер|BIB|Bib)\s*[-–—:]?\s*(\d+)", RegexOptions.IgnoreCase);
                if (mBib.Success) extra.Bib = mBib.Groups[1].Value;

                var mYear = Regex.Match(body, @"Год рождения\s*[-–—:]?\s*(\d{4})", RegexOptions.IgnoreCase);
                if (mYear.Success && int.TryParse(mYear.Groups[1].Value, out int y))
                    extra.BirthYear = y;
            }
            catch { }
            return extra;
        }

        // ---------------------------------------------------------------
        //  Парсинг team_results
        // ---------------------------------------------------------------

        private List<TeamInfo> CollectTeams(IWebDriver driver)
        {
            var teams = new List<TeamInfo>();
            var sections = driver.FindElements(By.CssSelector("section.rz-report-section"));

            foreach (var section in sections)
            {
                try
                {
                    var titleEl = section.FindElements(By.CssSelector("h2.rz-public-report-section-title")).FirstOrDefault();
                    string sectionTitle = titleEl?.Text.Trim() ?? "Команды";

                    var rows = section.FindElements(By.CssSelector("table tbody tr"));
                    foreach (var row in rows)
                    {
                        try
                        {
                            var rankCell = row.FindElements(By.CssSelector("td.rank")).FirstOrDefault();
                            var nameCell = row.FindElements(By.CssSelector("th.primary")).FirstOrDefault();
                            if (nameCell == null) continue;

                            var link = nameCell.FindElements(By.CssSelector("a")).FirstOrDefault();
                            if (link == null) continue;

                            string teamName = link.Text.Trim();
                            if (string.IsNullOrEmpty(teamName)) continue;

                            string href = link.GetAttribute("href") ?? "";
                            string rank = rankCell?.Text.Trim() ?? "";

                            var resultCell = row.FindElements(By.CssSelector("td.result")).FirstOrDefault();
                            string teamTime = resultCell?.Text.Trim() ?? "";

                            var membersEl = nameCell.FindElements(By.CssSelector("small.team-members")).FirstOrDefault();
                            string membersText = membersEl?.Text.Trim() ?? "";
                            var members = membersText
                                .Split(',')
                                .Select(s => s.Trim())
                                .Where(s => !string.IsNullOrEmpty(s))
                                .ToList();

                            teams.Add(new TeamInfo
                            {
                                Section = sectionTitle,
                                Rank = rank,
                                Name = teamName,
                                Url = ResolveAbsoluteUrl(driver, href),
                                TeamTime = NormalizeTime(teamTime),
                                Members = members
                            });
                        }
                        catch (StaleElementReferenceException) { }
                    }
                }
                catch (StaleElementReferenceException) { }
            }
            return teams;
        }

        // ---------------------------------------------------------------
        //  Утилиты
        // ---------------------------------------------------------------

        private string ResolveAbsoluteUrl(IWebDriver driver, string href)
        {
            if (string.IsNullOrEmpty(href)) return href;
            if (href.StartsWith("http://") || href.StartsWith("https://")) return href;
            try
            {
                var current = new Uri(driver.Url);
                string origin = current.GetLeftPart(UriPartial.Authority);
                return href.StartsWith("/") ? origin + href : origin + "/" + href;
            }
            catch { return href; }
        }

        private string ExtractRaceId(string url)
        {
            var m = Regex.Match(url, @"/races/(\d+)/");
            return m.Success ? m.Groups[1].Value : null;
        }

        private string ExtractBaseUrl(string url)
        {
            var m = Regex.Match(url, @"^(https?://[^/]+/[^/]+)");
            return m.Success ? m.Groups[1].Value : null;
        }

        private static string NormalizeName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "";
            var sb = new StringBuilder(name.Length);
            bool cap = true;
            foreach (char c in name)
            {
                if (char.IsWhiteSpace(c) || c == '-' || c == '(' || c == '.' || c == '/')
                { sb.Append(c); cap = true; }
                else if (char.IsLetter(c))
                { sb.Append(cap ? char.ToUpperInvariant(c) : char.ToLowerInvariant(c)); cap = false; }
                else
                { sb.Append(c); cap = false; }
            }
            return sb.ToString().Trim();
        }

        private string NormalizeTime(string time)
        {
            if (string.IsNullOrWhiteSpace(time)) return "";
            var m2 = Regex.Match(time.Trim(), @"^(\d{1,2}):(\d{2})[.,](\d{1,3})$");
            if (m2.Success)
            {
                string ms = m2.Groups[3].Value.PadRight(2, '0').Substring(0, 2);
                return $"00:{m2.Groups[1].Value.PadLeft(2, '0')}:{m2.Groups[2].Value}.{ms}";
            }
            var m3 = Regex.Match(time.Trim(), @"^(\d{1,2}):(\d{2}):(\d{2})(?:[.,](\d{1,3}))?$");
            if (m3.Success)
            {
                string ms = m3.Groups[4].Success
                    ? m3.Groups[4].Value.PadRight(2, '0').Substring(0, 2)
                    : "00";
                return $"{m3.Groups[1].Value.PadLeft(2, '0')}:{m3.Groups[2].Value}:{m3.Groups[3].Value}.{ms}";
            }
            return time.Trim();
        }

        private class TeamInfo
        {
            public string Section { get; set; }
            public string Rank { get; set; }
            public string Name { get; set; }
            public string Url { get; set; }
            public string TeamTime { get; set; }
            public List<string> Members { get; set; } = new List<string>();
        }

        private class ParticipantExtra
        {
            public string Name { get; set; } = "";
            public string Bib { get; set; } = "";
            public int? BirthYear { get; set; }
        }
    }
}
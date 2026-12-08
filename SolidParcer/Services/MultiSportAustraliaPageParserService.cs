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
    public class MultiSportAustraliaPageParserService : IPageParserService
    {
        // Селекторы подобраны на основе типичной разметки сайта и видимых фрагментов.
        // При необходимости их можно уточнить после анализа реального DOM.
        private const string ResultsTableSelector = "table"; // часто единственная таблица на странице результатов
        private const string ResultRowSelector = "tbody tr";
        private const string NextPageSelector = "a[rel='next'], .pagination a.next, button.next";

        public string ExtractEventTitle(IWebDriver driver)
        {
            try
            {
                // Пытаемся взять заголовок из h1 или из хлебных крошек
                var h1 = driver.FindElements(By.CssSelector("h1")).FirstOrDefault();
                if (h1 != null && !string.IsNullOrWhiteSpace(h1.Text))
                    return h1.Text.Trim();

                var breadcrumb = driver.FindElements(By.CssSelector(".breadcrumb li, .breadcrumbs li"))
                                       .LastOrDefault();
                if (breadcrumb != null && !string.IsNullOrWhiteSpace(breadcrumb.Text))
                    return breadcrumb.Text.Trim();
            }
            catch { }
            return null;
        }

        public string ExtractEventDate(IWebDriver driver)
        {
            try
            {
                // Ищем дату в тексте страницы в формате ДД.ММ.ГГГГ или YYYY-MM-DD
                string body = driver.FindElement(By.TagName("body")).Text;
                var m = Regex.Match(body, @"\b(\d{2}[./-]\d{2}[./-]\d{4})\b");
                if (m.Success)
                    return m.Value.Replace('/', '.').Replace('-', '.');

                m = Regex.Match(body, @"\b(\d{4}-\d{2}-\d{2})\b");
                if (m.Success && DateTime.TryParse(m.Value, out var dt))
                    return dt.ToString("dd.MM.yyyy");
            }
            catch { }
            return null;
        }

        public List<string> GetAvailableFormats(IWebDriver driver)
        {
            // На странице события обычно один зачёт, поэтому возвращаем один «формат».
            // Если понадобится обрабатывать несколько дистанций, логику можно расширить.
            var match = Regex.Match(driver.Url, @"/events/(\d+)/");
            if (match.Success)
                return new List<string> { match.Groups[1].Value };

            return new List<string> { "default" };
        }

        public List<ParticipantRecord> ParseFormat(IWebDriver driver, string format)
        {
            var records = new List<ParticipantRecord>();
            int page = 1;
            const int maxPages = 50;

            while (page <= maxPages)
            {
                if (!WaitForTable(driver))
                {
                    Console.WriteLine($"  Таблица результатов не найдена (страница {page}).");
                    break;
                }

                var pageRecords = ParseCurrentPage(driver, format);
                records.AddRange(pageRecords);
                Console.WriteLine($"  Страница {page}: собрано {pageRecords.Count} записей.");

                if (!TryGoToNextPage(driver))
                    break;

                page++;
                System.Threading.Thread.Sleep(500); // небольшая пауза для подгрузки
            }

            return records;
        }

        public List<ParticipantRecord> CollectAllRecords(IWebDriver driver)
        {
            var all = new List<ParticipantRecord>();
            var formats = GetAvailableFormats(driver);

            foreach (var format in formats)
            {
                Console.WriteLine($"\nПарсим зачёт: {format}");
                var recs = ParseFormat(driver, format);
                Console.WriteLine($"  Итого записей: {recs.Count}");
                all.AddRange(recs);
            }

            return all;
        }

        public Dictionary<string, string> GetRaceNames(IWebDriver driver)
        {
            // Название зачёта можно взять из заголовка страницы или из параметра format.
            var dict = new Dictionary<string, string>();
            var formats = GetAvailableFormats(driver);
            foreach (var f in formats)
            {
                // Пытаемся найти заголовок рядом с таблицей
                string name = ExtractEventTitle(driver) ?? f;
                dict[f] = name;
            }
            return dict;
        }

        // ---------- вспомогательные методы ----------

        private bool WaitForTable(IWebDriver driver)
        {
            try
            {
                var wait = new WebDriverWait(driver, TimeSpan.FromSeconds(20));
                wait.Until(d =>
                {
                    try
                    {
                        var tables = d.FindElements(By.CssSelector(ResultsTableSelector));
                        return tables.Any(t => t.Displayed && t.FindElements(By.CssSelector(ResultRowSelector)).Count > 0);
                    }
                    catch { return false; }
                });
                return true;
            }
            catch (WebDriverTimeoutException)
            {
                return false;
            }
        }

        private List<ParticipantRecord> ParseCurrentPage(IWebDriver driver, string format)
        {
            var records = new List<ParticipantRecord>();

            try
            {
                // Берём первую видимую таблицу с данными
                var table = driver.FindElements(By.CssSelector(ResultsTableSelector))
                                  .FirstOrDefault(t => t.Displayed && t.FindElements(By.CssSelector(ResultRowSelector)).Count > 0);

                if (table == null) return records;

                var rows = table.FindElements(By.CssSelector(ResultRowSelector));

                // Определяем индексы колонок по заголовкам (если есть thead)
                var (posIdx, nameIdx, timeIdx, genderIdx, catIdx, bibIdx) = GetColumnIndexes(table);

                foreach (var row in rows)
                {
                    var rec = ParseRow(row, posIdx, nameIdx, timeIdx, genderIdx, catIdx, bibIdx, format);
                    if (rec != null) records.Add(rec);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"  Ошибка парсинга страницы: {ex.Message}");
            }

            return records;
        }

        private (int pos, int name, int time, int gender, int category, int bib) GetColumnIndexes(IWebElement table)
        {
            int pos = -1, name = -1, time = -1, gender = -1, category = -1, bib = -1;

            try
            {
                var headers = table.FindElements(By.CssSelector("thead th, tr:first-child th, tr:first-child td"));
                for (int i = 0; i < headers.Count; i++)
                {
                    string text = headers[i].Text?.Trim().ToLowerInvariant() ?? "";
                    if (text.Contains("pos") || text.Contains("place") || text.Contains("rank"))
                        pos = i;
                    else if (text.Contains("name"))
                        name = i;
                    else if (text.Contains("time") || text.Contains("finish"))
                        time = i;
                    else if (text.Contains("gender") || text.Contains("sex"))
                        gender = i;
                    else if (text.Contains("category") || text.Contains("cat") || text.Contains("age group"))
                        category = i;
                    else if (text.Contains("bib") || text.Contains("number"))
                        bib = i;
                }
            }
            catch { }

            // Фолбэк: если заголовки не распознаны, используем типичный порядок
            if (pos == -1) pos = 0;
            if (name == -1) name = 1;
            if (time == -1) time = 2;
            if (gender == -1) gender = 3;
            if (category == -1) category = 4;

            return (pos, name, time, gender, category, bib);
        }

        private ParticipantRecord ParseRow(
            IWebElement row,
            int posIdx,
            int nameIdx,
            int timeIdx,
            int genderIdx,
            int catIdx,
            int bibIdx,
            string format)
        {
            try
            {
                var cells = row.FindElements(By.CssSelector("td"));
                if (cells.Count == 0) return null;

                string GetCell(int idx)
                {
                    return idx >= 0 && idx < cells.Count ? cells[idx].Text.Trim() : "";
                }

                string posText = GetCell(posIdx);
                string nameText = GetCell(nameIdx);
                string timeText = GetCell(timeIdx);
                string genderText = GetCell(genderIdx);
                string catText = GetCell(catIdx);
                string bibText = GetCell(bibIdx);

                // Извлекаем номер участника из ссылки (например, /results/individuals/3767)
                if (string.IsNullOrEmpty(bibText))
                {
                    try
                    {
                        var link = cells[nameIdx].FindElements(By.CssSelector("a[href*='/results/individuals/']"))
                                                 .FirstOrDefault();
                        if (link != null)
                        {
                            string href = link.GetAttribute("href");
                            var m = Regex.Match(href, @"/individuals/(\d+)");
                            if (m.Success) bibText = m.Groups[1].Value;
                        }
                    }
                    catch { }
                }

                // Разбираем имя: обычно "Имя ФАМИЛИЯ" или "Фамилия Имя"
                string firstName = "", lastName = "";
                var parts = nameText.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 2)
                {
                    // Если вторая часть капсом — вероятно, это фамилия
                    if (parts.Last().All(char.IsUpper) && parts.Last().Length > 1)
                    {
                        firstName = string.Join(" ", parts.Take(parts.Length - 1));
                        lastName = parts.Last();
                    }
                    else
                    {
                        lastName = parts[0];
                        firstName = string.Join(" ", parts.Skip(1));
                    }
                }
                else if (parts.Length == 1)
                {
                    firstName = parts[0];
                }

                // Пол
                string gender = "";
                if (genderText.IndexOf("female", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    genderText.StartsWith("F", StringComparison.OrdinalIgnoreCase))
                    gender = "Ж";
                else if (genderText.IndexOf("male", StringComparison.OrdinalIgnoreCase) >= 0 ||
                         genderText.StartsWith("M", StringComparison.OrdinalIgnoreCase))
                    gender = "М";

                // Статус и время
                string status = "finished";
                string time = "";
                string upperTime = timeText.ToUpperInvariant();
                if (upperTime.Contains("DNF")) status = "DNF";
                else if (upperTime.Contains("DNS")) status = "DNS";
                else if (upperTime.Contains("DSQ")) status = "DSQ";
                else if (!string.IsNullOrEmpty(timeText) && Regex.IsMatch(timeText, @"\d"))
                    time = NormalizeTime(timeText);
                else
                    status = "DNS";

                return new ParticipantRecord
                {
                    Number = bibText,
                    FirstName = firstName,
                    LastName = lastName,
                    OfficialTime = time,
                    Status = status,
                    Format = format,
                    Gender = gender,
                    Category = catText,
                    Place = posText, // сохраняем место из протокола, но DataProcessingService может пересчитать
                    Club = "" // при необходимости можно добавить извлечение клуба
                };
            }
            catch (Exception ex)
            {
                Console.WriteLine($"  Ошибка разбора строки: {ex.Message}");
                return null;
            }
        }

        private bool TryGoToNextPage(IWebDriver driver)
        {
            try
            {
                var nextBtn = driver.FindElements(By.CssSelector(NextPageSelector))
                                    .FirstOrDefault(b => b.Displayed && b.Enabled);
                if (nextBtn == null) return false;

                // Проверяем, не отключена ли кнопка
                string disabled = nextBtn.GetAttribute("disabled");
                string ariaDisabled = nextBtn.GetAttribute("aria-disabled");
                if (disabled != null || ariaDisabled?.Equals("true", StringComparison.OrdinalIgnoreCase) == true)
                    return false;

                string beforeUrl = driver.Url;
                string beforeFirstRow = GetFirstRowSignature(driver);

                try { nextBtn.Click(); }
                catch { ((IJavaScriptExecutor)driver).ExecuteScript("arguments[0].click();", nextBtn); }

                var wait = new WebDriverWait(driver, TimeSpan.FromSeconds(15));
                wait.Until(d =>
                {
                    string nowSig = GetFirstRowSignature(d);
                    return nowSig != null && nowSig != beforeFirstRow;
                });

                System.Threading.Thread.Sleep(300);
                return true;
            }
            catch (WebDriverTimeoutException)
            {
                return false;
            }
            catch
            {
                return false;
            }
        }

        private string GetFirstRowSignature(IWebDriver driver)
        {
            try
            {
                var table = driver.FindElements(By.CssSelector(ResultsTableSelector))
                                  .FirstOrDefault(t => t.Displayed);
                if (table == null) return null;
                var row = table.FindElements(By.CssSelector(ResultRowSelector)).FirstOrDefault();
                if (row == null) return null;
                var cells = row.FindElements(By.CssSelector("td"));
                return cells.Count > 0 ? string.Join("|", cells.Select(c => c.Text.Trim())) : null;
            }
            catch { return null; }
        }

        private string NormalizeTime(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            string cleaned = Regex.Replace(raw, @"[^\d:.]", "").Replace(',', '.');
            var parts = cleaned.Split(':');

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
                    ms = sp[1].PadRight(2, '0').Substring(0, 2);
                }
                else s = s.PadLeft(2, '0');
                return $"{h}:{m}:{s}.{ms}";
            }

            if (parts.Length == 2)
                return $"00:{parts[0].PadLeft(2, '0')}:{parts[1].PadLeft(2, '0')}.00";

            return cleaned;
        }
    }
}
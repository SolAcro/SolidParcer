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
    public class TimingLjubljanaPaginationHandlerService : IPaginationHandler
    {
        private const string TableSelector = "#MainContent_GridView1";
        private const string PaginationSelector = "#MainContent_GridView1 table";

        public List<ParticipantRecord> CollectRowsWithPagination(IWebDriver driver)
        {
            var all = new List<ParticipantRecord>();
            int page = 0;
            const int maxPages = 300;

            while (page++ < maxPages)
            {
                if (!WaitForDataRows(driver))
                {
                    Console.WriteLine("  Таблица данных не загрузилась.");
                    break;
                }

                System.Threading.Thread.Sleep(300);

                string beforeSig = GetFirstRowSignature(driver);

                var pageRecords = ParseCurrentPage(driver);
                Console.WriteLine($"    Страница {page}: записей {pageRecords.Count}");
                if (pageRecords.Count == 0) break;

                all.AddRange(pageRecords);

                if (!TryGoToNextPage(driver, beforeSig)) break;
            }
            return all;
        }

        // ---------------------------------------------------------------
        //  Ожидание реальных строк данных (а не пустой таблицы/заглушки)
        // ---------------------------------------------------------------

        private bool WaitForDataRows(IWebDriver driver)
        {
            try
            {
                new WebDriverWait(driver, TimeSpan.FromSeconds(30))
                    .Until(d =>
                    {
                        try
                        {
                            var table = d.FindElements(By.CssSelector(TableSelector)).FirstOrDefault();
                            if (table == null) return false;

                            var rows = table.FindElements(By.CssSelector("tbody tr"));
                            int dataRows = rows.Count(r =>
                            {
                                try
                                {
                                    var c = r.FindElements(By.CssSelector("td"));
                                    return c.Count >= 3 && c[0].GetAttribute("colspan") == null;
                                }
                                catch { return false; }
                            });
                            return dataRows >= 3; // ждём хотя бы 3 строки данных
                        }
                        catch { return false; }
                    });
                return true;
            }
            catch (WebDriverTimeoutException) { return false; }
        }

        // ---------------------------------------------------------------
        //  Разбор страницы — индексы колонок берём из заголовка
        // ---------------------------------------------------------------

        private List<ParticipantRecord> ParseCurrentPage(IWebDriver driver)
        {
            var records = new List<ParticipantRecord>();
            try
            {
                var table = driver.FindElement(By.CssSelector(TableSelector));
                var allRows = table.FindElements(By.CssSelector("tbody tr"));
                if (allRows.Count == 0) return records;

                // --- 1. Ищем строку заголовков (среди первых 3 строк tbody) ---
                int headerIdx = -1;
                List<string> headers = new List<string>();

                for (int i = 0; i < Math.Min(3, allRows.Count); i++)
                {
                    try
                    {
                        var ths = allRows[i].FindElements(By.CssSelector("th"));
                        if (ths.Count < 3) continue;

                        var texts = ths.Select(t =>
                        {
                            try { return CleanText(t.Text).ToLowerInvariant(); }
                            catch { return ""; }
                        }).ToList();

                        if (texts.Any(t => t.Contains("uvr") || t.Contains("št") ||
                                            t.Contains("priimek") || t.Contains("ime") ||
                                            t.Contains("rezultat")))
                        {
                            headers = texts;
                            headerIdx = i;
                            break;
                        }
                    }
                    catch (StaleElementReferenceException) { }
                }

                int idxBib, idxName, idxClub, idxResult, idxCategory, idxCountry;

                if (headerIdx >= 0 && headers.Count >= 3)
                {
                    Console.WriteLine($"    Заголовки ({headers.Count}): {string.Join(" | ", headers)}");

                    idxBib = headers.FindIndex(h => h == "št." || h == "st." || h.Contains("št") || h.Contains("bib") || h == "number");
                    idxName = headers.FindIndex(h => h.Contains("priimek") || h.Contains("ime") || h.Contains("name"));
                    idxClub = headers.FindIndex(h => h.Contains("klub") || h.Contains("club"));
                    idxResult = headers.FindIndex(h => h == "rezultat" || h.StartsWith("rezultat") || h == "time");
                    idxCategory = headers.FindIndex(h => h == "kat." || h.StartsWith("kat") ||
                                                         h.Contains("kategor") || h.Contains("categ"));
                    idxCountry = headers.FindIndex(h => h.Contains("držav") || h.Contains("drzav") ||
                                    h.Contains("country") || h.Contains("nacij"));

                    if (idxBib < 0) idxBib = 1;
                    if (idxName < 0) idxName = 2;
                    if (idxClub < 0) idxClub = 4;
                    if (idxResult < 0) idxResult = headers.Count >= 2 ? headers.Count - 2 : headers.Count - 1;
                    if (idxCategory < 0) idxCategory = headers.Count - 1;
                    if (idxCountry < 0) idxCountry = 3;
                }
                else
                {
                    // Фолбэк: поведение как раньше (для 1M-структуры)
                    Console.WriteLine("    Заголовки не распознаны, используем фолбэк");
                    idxBib = 1; idxName = 2; idxClub = 4; idxResult = 9; idxCategory = 10; idxCountry = 3;
                }

                Console.WriteLine($"    Индексы: bib={idxBib}, name={idxName}, club={idxClub}, result={idxResult}, cat={idxCategory}, country={idxCountry}");

                // --- 2. Парсим строки данных ---
                int startRow = headerIdx >= 0 ? headerIdx + 1 : 0;
                for (int i = startRow; i < allRows.Count; i++)
                {
                    var row = allRows[i];
                    try
                    {
                        var cells = row.FindElements(By.CssSelector("td"));
                        if (cells.Count == 0) continue;
                        if (cells[0].GetAttribute("colspan") != null) continue; // пейджер
                        if (cells.Count <= Math.Max(idxName, idxResult)) continue;

                        string bib = idxBib >= 0 && idxBib < cells.Count ? CleanText(cells[idxBib].Text) : "";
                        string fullName = idxName >= 0 && idxName < cells.Count ? CleanText(cells[idxName].Text) : "";
                        if (string.IsNullOrEmpty(fullName)) continue;

                        string club = idxClub >= 0 && idxClub < cells.Count ? CleanText(cells[idxClub].Text) : "";
                        string result = idxResult >= 0 && idxResult < cells.Count ? CleanText(cells[idxResult].Text) : "";
                        string catCell = idxCategory >= 0 && idxCategory < cells.Count ? CleanText(cells[idxCategory].Text) : "";
                        string country = idxCountry >= 0 && idxCountry < cells.Count ? CleanText(cells[idxCountry].Text).ToUpperInvariant() : "";

                        // "A/1" → "A"
                        string category = catCell;
                        int slash = catCell.IndexOf('/');
                        if (slash > 0) category = catCell.Substring(0, slash).Trim();

                        // "PRIIMEK IME" → last="PRIIMEK", first="IME"
                        string last = "", first = "";
                        var np = fullName.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                        if (np.Length >= 2) { last = np[0]; first = string.Join(" ", np.Skip(1)); }
                        else if (np.Length == 1) first = np[0];

                        // Статус и время
                        string status = "finished", time = "";
                        string upper = result.ToUpperInvariant();
                        if (string.IsNullOrEmpty(result) || result == "-" || result == "—") status = "DNS";
                        else if (upper.Contains("DNF")) status = "DNF";
                        else if (upper.Contains("DNS")) status = "DNS";
                        else if (upper.Contains("DSQ")) status = "DSQ";
                        else if (Regex.IsMatch(result, @"\d")) time = NormalizeTime(result);
                        else status = "DNS";

                        records.Add(new ParticipantRecord
                        {
                            Number = bib,
                            FirstName = first,
                            LastName = last,
                            OfficialTime = time,
                            Status = status,
                            Gender = "",
                            Category = category,
                            Club = club,
                            Country = country,
                            Place = ""
                        });
                    }
                    catch (StaleElementReferenceException) { }
                    catch (Exception ex) { Console.WriteLine($"    Строка пропущена: {ex.Message}"); }
                }
            }
            catch (Exception ex) { Console.WriteLine($"  Ошибка парсинга: {ex.Message}"); }
            return records;
        }

        // ---------------------------------------------------------------
        //  Пагинация через прямой __doPostBack
        // ---------------------------------------------------------------

        private bool TryGoToNextPage(IWebDriver driver, string beforeSig)
        {
            try
            {
                var pagination = driver.FindElements(By.CssSelector(PaginationSelector)).FirstOrDefault();
                if (pagination == null) return false;

                var currentSpan = pagination.FindElements(By.CssSelector("span")).FirstOrDefault();
                if (currentSpan == null || !int.TryParse(currentSpan.Text.Trim(), out int current)) return false;

                int target = current + 1;

                // Убеждаемся, что такая страница вообще есть в пейджере
                bool pageExists = pagination.FindElements(By.CssSelector("a"))
                    .Any(a =>
                    {
                        try { return a.Text.Trim() == target.ToString(); }
                        catch { return false; }
                    });
                if (!pageExists)
                {
                    Console.WriteLine($"    Страница {target} в пейджере отсутствует — конец.");
                    return false;
                }

                var js = (IJavaScriptExecutor)driver;

                // ★ Прямой ASP.NET postback — надёжнее, чем клик по ссылке
                try
                {
                    js.ExecuteScript(
                        $"__doPostBack('ctl00$MainContent$GridView1','Page${target}');");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"    Ошибка __doPostBack: {ex.Message}");
                    return false;
                }

                try
                {
                    new WebDriverWait(driver, TimeSpan.FromSeconds(45))
                        .Until(d =>
                        {
                            try
                            {
                                string now = GetFirstRowSignature(d);
                                return !string.IsNullOrEmpty(now) && now != beforeSig;
                            }
                            catch { return false; }
                        });
                }
                catch (WebDriverTimeoutException)
                {
                    Console.WriteLine("    Таймаут ожидания следующей страницы.");
                    return false;
                }

                return true;
            }
            catch (Exception ex) { Console.WriteLine($"    Ошибка пагинации: {ex.Message}"); return false; }
        }

        private string GetFirstRowSignature(IWebDriver driver)
        {
            try
            {
                var table = driver.FindElement(By.CssSelector(TableSelector));
                foreach (var row in table.FindElements(By.CssSelector("tbody tr")))
                {
                    var cells = row.FindElements(By.CssSelector("td"));
                    if (cells.Count < 3) continue;
                    if (cells[0].GetAttribute("colspan") != null) continue;

                    string bib = cells.Count > 1 ? cells[1].Text.Trim() : "";
                    string name = cells.Count > 2 ? cells[2].Text.Trim() : "";
                    return $"{bib}|{name}";
                }
            }
            catch (StaleElementReferenceException) { }
            catch { }
            return null;
        }

        private static string CleanText(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            s = s.Replace("\u00A0", " ").Trim();
            if (s == "&nbsp;") s = "";
            return s;
        }

        private string NormalizeTime(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            var parts = raw.Trim().Split(':');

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

            if (parts.Length == 2)
                return $"00:{parts[0].PadLeft(2, '0')}:{parts[1].PadLeft(2, '0')}.00";

            return raw.Trim();
        }
    }
}
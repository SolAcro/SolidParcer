using OpenQA.Selenium;
using OpenQA.Selenium.Support.UI;
using SolidParcer.Interfaces;
using SolidParcer.Models;
using System;
using System.Collections.Generic;
using System.Linq;

namespace SolidParcer.Services
{
    public class ResultsZonePaginationHandlerService : IPaginationHandler
    {
        private const string RowSelector = "table#heats-table tbody tr[data-pk]";
        private const string NextPageButtonSelector = "ul.pagination button[aria-label='Go to next page']";

        public List<ParticipantRecord> CollectRowsWithPagination(IWebDriver driver)
        {
            var allRecords = new List<ParticipantRecord>();
            int currentPage = 1;
            const int maxPages = 100;

            while (currentPage <= maxPages)
            {
                try
                {
                    new WebDriverWait(driver, TimeSpan.FromSeconds(15))
                        .Until(d => d.FindElements(By.CssSelector(RowSelector)).Count > 0);
                }
                catch (WebDriverTimeoutException)
                {
                    Console.WriteLine($"  Таблица не появилась (страница {currentPage}).");
                    break;
                }

                var rows = driver.FindElements(By.CssSelector(RowSelector));
                if (rows.Count == 0) break;

                string prevPk = rows[0].GetAttribute("data-pk");
                Console.WriteLine($"  Страница {currentPage}: строк {rows.Count}");

                foreach (var row in rows)
                {
                    var rec = ParseRow(row);
                    if (rec != null) allRecords.Add(rec);
                }

                var nextBtn = driver.FindElements(By.CssSelector(NextPageButtonSelector))
                                    .FirstOrDefault(b => b.Displayed);
                if (nextBtn == null) break;

                var parent = nextBtn.FindElement(By.XPath(".."));
                if ((parent.GetAttribute("class") ?? "").Contains("disabled")) break;

                try { nextBtn.Click(); }
                catch { ((IJavaScriptExecutor)driver).ExecuteScript("arguments[0].click();", nextBtn); }

                try
                {
                    new WebDriverWait(driver, TimeSpan.FromSeconds(15))
                        .Until(d =>
                        {
                            var r = d.FindElements(By.CssSelector(RowSelector));
                            return r.Count > 0 && r[0].GetAttribute("data-pk") != prevPk;
                        });
                }
                catch (WebDriverTimeoutException) { break; }

                currentPage++;
            }

            return allRecords;
        }

        private ParticipantRecord ParseRow(IWebElement row)
        {
            try
            {
                string pk = row.GetAttribute("data-pk") ?? "";
                var cellsByIndex = new Dictionary<int, IWebElement>();
                foreach (var cell in row.FindElements(By.CssSelector("td[aria-colindex]")))
                {
                    if (int.TryParse(cell.GetAttribute("aria-colindex"), out int idx))
                        cellsByIndex[idx] = cell;
                }

                string number = pk;
                if (cellsByIndex.TryGetValue(5, out var numCell))
                {
                    var bib = numCell.FindElements(By.CssSelector(".bib")).FirstOrDefault();
                    if (bib != null) number = bib.Text.Trim();
                }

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

                string fullName = "";
                if (cellsByIndex.TryGetValue(7, out var nameCell))
                {
                    var nameEl = nameCell.FindElements(By.CssSelector(".participant-summary__name")).FirstOrDefault();
                    if (nameEl != null) fullName = nameEl.Text.Trim();
                }

                string category = "";
                if (cellsByIndex.TryGetValue(8, out var catCell))
                {
                    var catSpan = catCell.FindElements(By.CssSelector(".category")).FirstOrDefault();
                    if (catSpan != null) category = catSpan.Text.Trim();
                }

                string rawResult = "";
                if (cellsByIndex.TryGetValue(11, out var resCell))
                    rawResult = resCell.Text.Trim();

                string lastName = "", firstName = "";
                var parts = fullName.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 2) { lastName = parts[0]; firstName = string.Join(" ", parts.Skip(1)); }
                else if (parts.Length == 1) firstName = parts[0];

                string status = "finished";
                string time = "";
                string upper = rawResult.ToUpperInvariant();
                if (upper == "DNF") status = "DNF";
                else if (upper == "DNS") status = "DNS";
                else if (upper == "DSQ") status = "DSQ";
                else if (string.IsNullOrEmpty(rawResult)) status = "DNS";
                else time = rawResult;

                return new ParticipantRecord
                {
                    Number = number,
                    FirstName = firstName,
                    LastName = lastName,
                    OfficialTime = time,
                    Status = status,
                    Gender = gender,
                    Category = category,
                    Place = "" // заполняется в DataProcessingService.CalculatePlaces
                };
            }
            catch { return null; }
        }
    }
}
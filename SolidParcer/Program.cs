using SolidParcer.Interfaces;
using SolidParcer.Models;
using SolidParcer.Services;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

class Program
{
    static void Main(string[] args)
    {
        OfficeOpenXml.ExcelPackage.License.SetNonCommercialPersonal("UniversalParser");
        NameGenderLoader.LoadGenderMap();
        Console.WriteLine("=== Универсальный парсер результатов ===\n");

        var userInteraction = new UserInteractionService();
        var dataProcessing = new DataProcessingService();
        var excelExport = new ExcelExportService(dataProcessing);

        while (true)
        {
            Console.WriteLine();
            Console.WriteLine("─── Главное меню ───");
            Console.WriteLine("  1. Парсить результаты с сайта");
            Console.WriteLine("  2. Импортировать готовый xlsx и разбить на папки");
            Console.WriteLine("  0. Выход");
            Console.Write("Выбор [1]: ");
            string mode = Console.ReadLine()?.Trim();
            if (mode == "0" || string.Equals(mode, "exit", StringComparison.OrdinalIgnoreCase)
                             || string.Equals(mode, "q", StringComparison.OrdinalIgnoreCase))
                break;
            if (string.IsNullOrEmpty(mode)) mode = "1";

            try
            {
                if (mode == "2")
                    RunImportMode(userInteraction, excelExport);
                else
                    RunParseMode(userInteraction, dataProcessing, excelExport);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"\nКритическая ошибка: {ex.Message}");
                Console.WriteLine(ex.StackTrace);
            }

            Console.WriteLine("\nНажмите Enter для возврата в меню...");
            Console.ReadLine();
        }

        Console.WriteLine("\nЗавершение работы.");
    }

    // =================================================================
    //  Режим 1: парсинг с сайта
    // =================================================================

    static void RunParseMode(
        UserInteractionService userInteraction,
        DataProcessingService dataProcessing,
        ExcelExportService excelExport)
    {
        string url = userInteraction.AskUrl();
        if (string.IsNullOrEmpty(url)) return;

        IPageParserService pageParser = null;
        IPaginationHandler paginationHandler = null;
        bool useWebDriver = true;

        if (url.Contains("heroleague.ru"))
        {
            paginationHandler = new HeroLeaguePaginationHandlerService();
            pageParser = new HeroLeaguePageParserService(paginationHandler);
        }
        else if (url.Contains("results.zone"))
        {
            if (url.Contains("/team_results"))
                pageParser = new ResultsZoneTeamPageParserService();
            else
            {
                string basePath = ExtractBasePath(url);
                paginationHandler = new ResultsZonePaginationHandlerService();
                pageParser = new ResultsZonePageParserService(paginationHandler, basePath);
            }
        }
        else if (url.Contains("fatracing.ru/"))
        {
            pageParser = new FatracingPageParserService();
        }
        else if (url.Contains("endu.net/events/") && url.Contains("/results"))
        {
            pageParser = new EnduNetPageParserService();
        }
        else if (url.Contains("live.myrace.info"))
        {
            pageParser = new MyRaceInfoPageParserService();
        }
        else if (url.Contains("tourderussie.ru"))
        {
            var apiParser = new TourDeRussieApiParserService();
            useWebDriver = false;

            string eventIdFromUrl = apiParser.ExtractEventIdFromUrl(url);
            if (!string.IsNullOrEmpty(eventIdFromUrl))
            {
                apiParser.SetEventId(eventIdFromUrl);
            }
            else
            {
                var events = apiParser.GetAvailableEventsAsync().GetAwaiter().GetResult();
                if (events == null || !events.Any())
                {
                    Console.WriteLine("Нет доступных событий.");
                    return;
                }

                var available = events.Where(e => e.is_results_visible && e.status == "completed").ToList();
                if (!available.Any())
                {
                    Console.WriteLine("Нет событий с опубликованными результатами.");
                    return;
                }

                Console.WriteLine("Доступные события:");
                for (int i = 0; i < available.Count; i++)
                {
                    var e = available[i];
                    Console.WriteLine($"{i + 1}. {e.name} - {e.location} ({e.date})");
                }

                Console.Write("Выберите номер события (или введите его ID): ");
                string input = Console.ReadLine()?.Trim() ?? "";
                string selectedId = null;
                if (int.TryParse(input, out int idx) && idx >= 1 && idx <= available.Count)
                    selectedId = available[idx - 1].id;
                else if (System.Text.RegularExpressions.Regex.IsMatch(input, @"^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$"))
                    selectedId = input;

                if (string.IsNullOrEmpty(selectedId))
                {
                    Console.WriteLine("Неверный выбор.");
                    return;
                }

                apiParser.SetEventId(selectedId);
            }

            pageParser = apiParser;
        }
        else if (url.Contains("racetime.online"))
        {
            pageParser = new RacetimeApiParserService();
        }
        else if (url.Contains("timingljubljana.si"))
        {
            paginationHandler = new TimingLjubljanaPaginationHandlerService();
            pageParser = new TimingLjubljanaPageParserService(paginationHandler);
        }
        else if (url.Contains("/event/") &&
                 (url.Contains("events.topliga.ru") ||
                  url.Contains("topliga.ru") ||
                  url.Contains("russiarunning.com")))
        {
            pageParser = new RussiaRunningPageParserService();
        }
        else if (url.Contains("procyclingstats.com"))
        {
            pageParser = new ProCyclingStatsPageParserService();
        }
        else if (url.Contains("results.entries.co.za"))
        {
            pageParser = new EntriesCoZaPageParserService();
        }
        else if (url.Contains("granfondo.ru/results/"))
        {
            pageParser = new GranFondoTTTPageParserService();
        }
        else if (url.Contains("multisportaustralia.com.au"))
        {
            pageParser = new MultiSportAustraliaPageParserService();
        }
        else
        {
            Console.WriteLine("Сайт не поддерживается.");
            return;
        }

        string eventTitle = null;
        string eventDate = null;
        List<ParticipantRecord> allRecords = null;
        Dictionary<string, string> raceNames = null;

        if (useWebDriver)
        {
            using var webDriverService = new WebDriverService();
            using var driver = webDriverService.CreateDriver();

            try
            {
                string cleanUrl = url.Split('#')[0];
                driver.Navigate().GoToUrl(cleanUrl);
                userInteraction.ShowMessage("Страница загружается...");

                var wait = new OpenQA.Selenium.Support.UI.WebDriverWait(driver, TimeSpan.FromSeconds(30));

                if (url.Contains("heroleague.ru"))
                {
                    wait.Until(drv => drv.FindElements(
                        OpenQA.Selenium.By.CssSelector("input[type='radio'][name='format']")).Count > 0);
                }
                else if (url.Contains("results.zone"))
                {
                    if (url.Contains("/team_results"))
                        wait.Until(drv => drv.FindElements(
                            OpenQA.Selenium.By.CssSelector("section.rz-report-section tbody tr")).Count > 0);
                    else
                        wait.Until(drv => drv.FindElements(
                            OpenQA.Selenium.By.CssSelector("a[href*='/races/']")).Count > 0 ||
                            drv.FindElements(
                            OpenQA.Selenium.By.CssSelector(".heats_table")).Count > 0);
                }
                else if (url.Contains("fatracing.ru/"))
                {
                    wait.Until(drv => drv.FindElements(
                        OpenQA.Selenium.By.CssSelector("div[data-event-protocol-race]")).Count > 0);
                }
                else if (url.Contains("endu.net"))
                {
                    wait.Until(drv => drv.FindElements(
                        OpenQA.Selenium.By.CssSelector("table")).Count > 0);
                }
                else if (url.Contains("live.myrace.info"))
                {
                    wait.Until(drv =>
                    {
                        try
                        {
                            var tables = drv.FindElements(OpenQA.Selenium.By.CssSelector("table"));
                            foreach (var t in tables)
                            {
                                try
                                {
                                    var ths = t.FindElements(OpenQA.Selenium.By.CssSelector(
                                        "thead th, tr:first-child td"));
                                    foreach (var th in ths)
                                    {
                                        try
                                        {
                                            string txt = th.Text?.ToLowerInvariant() ?? "";
                                            if (txt.Contains("время") || txt.Contains("time"))
                                                return true;
                                        }
                                        catch { }
                                    }
                                }
                                catch { }
                            }
                        }
                        catch { }
                        return false;
                    });
                }
                else if (url.Contains("timingljubljana.si"))
                {
                    try
                    {
                        ((OpenQA.Selenium.IJavaScriptExecutor)driver).ExecuteScript(
                            "var b = document.getElementById('bannerPiskotek'); if (b) b.style.display = 'none';");
                    }
                    catch { }

                    wait.Until(drv => drv.FindElements(
                        OpenQA.Selenium.By.CssSelector("#MainContent_GridView1")).Count > 0);
                }
                else if (url.Contains("racetime.online"))
                {
                    wait.Until(drv => drv.FindElements(
                        OpenQA.Selenium.By.CssSelector("h1.display-5")).Count > 0);
                }
                else if (url.Contains("procyclingstats.com"))
                {
                    wait.Until(drv => drv.FindElements(
                        OpenQA.Selenium.By.CssSelector("table.results, table.basic")).Count > 0);
                }
                else if (url.Contains("topliga.ru") || url.Contains("russiarunning.com"))
                {
                    wait.Until(drv =>
                    {
                        try
                        {
                            var cfg = ((OpenQA.Selenium.IJavaScriptExecutor)drv)
                                .ExecuteScript("return window.config && window.config.raceId;");
                            return cfg != null;
                        }
                        catch { return false; }
                    });
                }
                else if (url.Contains("results.entries.co.za"))
                {
                    wait.Until(drv => drv.FindElements(
                        OpenQA.Selenium.By.CssSelector("a[href*='results_by_person.aspx?PID=']")).Count > 0);
                }
                else if (url.Contains("tracksport.live"))
                {
                    wait.Until(drv =>
                    {
                        try
                        {
                            string body = drv.FindElement(OpenQA.Selenium.By.TagName("body")).Text;
                            return body.Contains("BIB") && body.Contains("Time");
                        }
                        catch { return false; }
                    });
                }
                else if (url.Contains("granfondo.ru/results/"))
                {
                    wait.Until(drv =>
                    {
                        try
                        {
                            string body = drv.FindElement(OpenQA.Selenium.By.TagName("body")).Text;
                            return body.Contains("Мужчины") || body.Contains("Женщины");
                        }
                        catch { return false; }
                    });
                }
                else if (url.Contains("multisportaustralia.com.au"))
                {
                    wait.Until(drv =>
                    {
                        try
                        {
                            var tables = drv.FindElements(OpenQA.Selenium.By.CssSelector("table"));
                            foreach (var t in tables)
                            {
                                try
                                {
                                    if (t.Displayed && t.FindElements(OpenQA.Selenium.By.CssSelector("tbody tr")).Count > 0)
                                    {
                                        var headers = t.FindElements(OpenQA.Selenium.By.CssSelector(
                                            "thead th, tr:first-child th, tr:first-child td"));
                                        foreach (var h in headers)
                                        {
                                            try
                                            {
                                                string txt = h.Text?.ToLowerInvariant() ?? "";
                                                if (txt.Contains("name") || txt.Contains("time") ||
                                                    txt.Contains("pos") || txt.Contains("rank") ||
                                                    txt.Contains("bib") || txt.Contains("category"))
                                                    return true;
                                            }
                                            catch { }
                                        }
                                    }
                                }
                                catch { }
                            }

                            if (drv.FindElements(OpenQA.Selenium.By.CssSelector(
                                    "a[href*='/results/individuals/']")).Count > 0)
                                return true;
                        }
                        catch { }
                        return false;
                    });
                }

                eventTitle = pageParser.ExtractEventTitle(driver);
                eventDate = pageParser.ExtractEventDate(driver);

                userInteraction.ShowMessage($"Извлечено название: {eventTitle ?? "не найдено"}");
                userInteraction.ShowMessage($"Извлечена дата: {eventDate ?? "не найдена"}");

                if (string.IsNullOrEmpty(eventTitle))
                    eventTitle = userInteraction.AskTitle("Мероприятие");
                if (string.IsNullOrEmpty(eventDate))
                    eventDate = userInteraction.AskDate("01.01.2026");

                allRecords = pageParser.CollectAllRecords(driver);
                raceNames = pageParser.GetRaceNames(driver);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Критическая ошибка при парсинге: {ex.Message}");
                return;
            }
        }
        else
        {
            var apiParser = pageParser as TourDeRussieApiParserService;
            if (apiParser == null)
            {
                Console.WriteLine("Ошибка: парсер не является TourDeRussieApiParserService.");
                return;
            }

            allRecords = apiParser.CollectAllRecords(null);
            eventTitle = apiParser.ExtractEventTitle(null);
            eventDate = apiParser.ExtractEventDate(null);
            raceNames = apiParser.GetRaceNames(null);
        }

        if (allRecords != null && allRecords.Any())
        {
            try
            {
                excelExport.Export(allRecords, eventTitle, eventDate, raceNames);
                userInteraction.ShowMessage($"\nВсего собрано записей: {allRecords.Count}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Ошибка при экспорте: {ex.Message}");
            }
        }
        else
        {
            Console.WriteLine("Не удалось собрать данные.");
        }
    }

    // =================================================================
    //  Режим 2: импорт готового xlsx
    // =================================================================

    static void RunImportMode(UserInteractionService userInteraction, ExcelExportService excelExport)
    {
        Console.Write("\nВведите путь к xlsx-файлу смешанного протокола: ");
        string filePath = Console.ReadLine()?.Trim().Trim('"');

        if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath))
        {
            Console.WriteLine($"Файл не найден: {filePath}");
            return;
        }

        try
        {
            var importer = new ExcelImportService();
            var imported = importer.Import(filePath);

            Console.WriteLine($"\nНазвание события: {imported.Title}");
            Console.WriteLine($"Дата: {imported.Date}");
            Console.WriteLine($"Формат (из имени файла): {imported.Format}");
            Console.WriteLine($"Записей: {imported.Records.Count}");

            var byGender = imported.Records.GroupBy(r => r.Gender)
                                           .ToDictionary(g => string.IsNullOrEmpty(g.Key) ? "(нет)" : g.Key, g => g.Count());
            Console.WriteLine($"По полу: {string.Join(", ", byGender.Select(kv => $"{kv.Key}={kv.Value}"))}");

            var byCat = imported.Records.GroupBy(r => r.Category)
                                        .Where(g => !string.IsNullOrEmpty(g.Key))
                                        .OrderByDescending(g => g.Count())
                                        .Take(5)
                                        .ToDictionary(g => g.Key, g => g.Count());
            Console.WriteLine($"Топ категорий: {string.Join(", ", byCat.Select(kv => $"'{kv.Key}'={kv.Value}"))}");

            string eventTitle = imported.Title;
            if (string.IsNullOrEmpty(eventTitle))
                eventTitle = userInteraction.AskTitle("Мероприятие");

            string eventDate = imported.Date;
            if (string.IsNullOrEmpty(eventDate))
                eventDate = userInteraction.AskDate("01.01.2026");

            var raceNames = new Dictionary<string, string>
            {
                { imported.Format, imported.Format }
            };

            Console.WriteLine("\nРазбиваем на папки...");
            excelExport.Export(imported.Records, eventTitle, eventDate, raceNames);

            Console.WriteLine($"\nГотово! Записей обработано: {imported.Records.Count}");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Ошибка импорта: {ex.Message}");
        }
    }

    // =================================================================
    //  Утилиты
    // =================================================================

    private static string ExtractBasePath(string url)
    {
        var uri = new Uri(url);
        string path = uri.AbsolutePath.Trim('/');
        var parts = path.Split('/');
        return parts.Length > 0 ? parts[0] : "gf-dubna-2026";
    }
}
using OfficeOpenXml;
using SolidParcer.Interfaces;
using SolidParcer.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SolidParcer.Services
{
    public class ExcelExportService : IExcelExportService
    {
        private readonly string _templatePath;
        private readonly IDataProcessingService _dataProcessing;

        public ExcelExportService(IDataProcessingService dataProcessing)
        {
            _dataProcessing = dataProcessing;
            _templatePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "template.xlsx");
        }

        public void Export(List<ParticipantRecord> allRecords, string eventTitle, string eventDate, Dictionary<string, string> raceNames)
        {
            var uniqueRecords = _dataProcessing.RemoveDuplicates(allRecords);
            _dataProcessing.AssignGender(uniqueRecords);
            _dataProcessing.CalculatePlaces(uniqueRecords);

            string safeTitle = string.Join("_", eventTitle.Split(Path.GetInvalidFileNameChars()));
            string safeDate = string.Join("_", eventDate.Split(Path.GetInvalidFileNameChars()));
            string rootFolder = $"Results_{safeTitle}_{safeDate}";

            int counter = 1;
            string originalFolder = rootFolder;
            while (Directory.Exists(rootFolder))
                rootFolder = $"{originalFolder}_{counter++}";

            Directory.CreateDirectory(rootFolder);
            string mixedFolder = Path.Combine(rootFolder, "Смешанные");
            string genderFolder = Path.Combine(rootFolder, "По полу");
            string categoryFolder = Path.Combine(rootFolder, "По категориям");
            Directory.CreateDirectory(mixedFolder);
            Directory.CreateDirectory(genderFolder);

            var formatGroups = uniqueRecords.GroupBy(r => r.Format);

            foreach (var group in formatGroups)
            {
                string format = group.Key;
                var records = group.ToList();

                string raceName = raceNames != null && raceNames.ContainsKey(format)
                    ? raceNames[format] : format;
                string safeRaceName = string.Join("_", raceName.Split(Path.GetInvalidFileNameChars()));

                // ★ Единая «базовая» часть заголовка для всех файлов формата
                string baseTitle = CombineTitle(eventTitle, raceName);

                string mixedPath = Path.Combine(mixedFolder, $"{safeRaceName}.xlsx");
                WriteExcelFile(records, mixedPath, baseTitle, eventDate, includeGender: true);

                var genderGroups = records.GroupBy(r => r.Gender)
                                          .Where(g => g.Key != "Неизвестно" && !string.IsNullOrEmpty(g.Key));
                foreach (var gGroup in genderGroups)
                {
                    string gender = gGroup.Key;
                    var genderRecords = _dataProcessing.RecalculatePlaces(gGroup.ToList());
                    string genderPath = Path.Combine(genderFolder, $"{safeRaceName}-{gender}.xlsx");

                    // ★ Раньше было $"{eventTitle} - {raceName} - {gender}" → дублирование
                    WriteExcelFile(genderRecords, genderPath,
                                   CombineTitle(baseTitle, gender),
                                   eventDate, includeGender: true);
                }

                var hasCategories = records.Any(r => !string.IsNullOrEmpty(r.Category) && !IsTimeFormat(r.Category));
                if (hasCategories)
                {
                    if (!Directory.Exists(categoryFolder))
                        Directory.CreateDirectory(categoryFolder);

                    var categoryGroups = records.GroupBy(r => r.Category)
                                                .Where(g => !string.IsNullOrEmpty(g.Key) && !IsTimeFormat(g.Key));
                    foreach (var catGroup in categoryGroups)
                    {
                        string category = catGroup.Key;
                        var categoryRecords = _dataProcessing.RecalculatePlaces(catGroup.ToList());
                        string safeCategory = string.Join("_", category.Split(Path.GetInvalidFileNameChars()));
                        string categoryPath = Path.Combine(categoryFolder, $"{safeRaceName}-{safeCategory}.xlsx");

                        WriteExcelFile(categoryRecords, categoryPath,
                                       CombineTitle(baseTitle, category),
                                       eventDate, includeGender: true);
                    }
                }
            }

            Console.WriteLine($"Все файлы сохранены в папке: {rootFolder}");
        }

        /// <summary>
        /// Склеивает базовую часть заголовка с суффиксом (race/gender/category),
        /// не допуская дублирования:
        ///   "Q27"          + "Q27"          → "Q27"        (равны)
        ///   "Q27"          + "Q27 - М"      → "Q27 - М"    (suffix начинается с base)
        ///   "Q27 - М"      + "Q27"          → "Q27 - М"    (base начинается с suffix)
        ///   "Gran Fondo"   + "Volokolamsk"  → "Gran Fondo - Volokolamsk"  (разные)
        /// </summary>
        private static string CombineTitle(string baseTitle, string suffix)
        {
            baseTitle = (baseTitle ?? "").Trim();
            suffix = (suffix ?? "").Trim();

            if (string.IsNullOrEmpty(suffix)) return baseTitle;
            if (string.IsNullOrEmpty(baseTitle)) return suffix;
            if (string.Equals(baseTitle, suffix, StringComparison.OrdinalIgnoreCase))
                return baseTitle;

            if (StartsWithWordBoundary(suffix, baseTitle)) return suffix;
            if (StartsWithWordBoundary(baseTitle, suffix)) return baseTitle;

            return $"{baseTitle} - {suffix}";
        }

        private static bool StartsWithWordBoundary(string s, string prefix)
        {
            if (!s.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return false;
            if (s.Length == prefix.Length) return true;
            // Следующий символ не буква/цифра → это граница слова.
            // Так "Gran" и "Grand Prix" НЕ склеятся как префикс.
            return !char.IsLetterOrDigit(s[prefix.Length]);
        }

        private bool IsTimeFormat(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            return System.Text.RegularExpressions.Regex.IsMatch(text, @"^\d{1,2}:\d{2}(:\d{2})?$") ||
                   System.Text.RegularExpressions.Regex.IsMatch(text, @"^\d{1,2}:\d{2}:\d{2}\.\d{2}$");
        }

        private void WriteExcelFile(List<ParticipantRecord> records, string filePath, string title, string date, bool includeGender)
        {
            if (!File.Exists(_templatePath))
            {
                Console.WriteLine($"Шаблон {_templatePath} не найден. Используется встроенное форматирование.");
                WriteExcelFileFallback(records, filePath, title, date, includeGender);
                return;
            }

            File.Copy(_templatePath, filePath, true);
            using (var package = new ExcelPackage(new FileInfo(filePath)))
            {
                var worksheet = package.Workbook.Worksheets[0];
                worksheet.Cells[1, 1].Value = title;
                worksheet.Cells[2, 1].Value = date;

                int startRow = 7;
                int lastRow = worksheet.Dimension?.Rows ?? startRow;
                if (lastRow >= startRow)
                    worksheet.DeleteRow(startRow, lastRow - startRow + 1);

                var sorted = records
                    .OrderBy(r => int.TryParse(r.Place, out int p) ? p : int.MaxValue)
                    .ThenBy(r => r.LastName ?? "", StringComparer.OrdinalIgnoreCase)
                    .ToList();

                int row = startRow;
                foreach (var rec in sorted)
                {
                    string statusDisplay = rec.Status switch
                    {
                        "finished" or "Q" => "",
                        "notstarted" => "DNS",
                        "disqualified" => "DSQ",
                        "notfinished" or "running" or "retired" or "quarantine" => "DNF",
                        _ => rec.Status
                    };

                    string time = rec.OfficialTime;
                    if (rec.Status != "finished")
                        time = "";

                    // Колонка 1 — Место
                    if (int.TryParse(rec.Place, out int placeNum))
                        worksheet.Cells[row, 1].Value = placeNum;
                    else
                        worksheet.Cells[row, 1].Value = "";

                    worksheet.Cells[row, 2].Value = int.TryParse(rec.Number, out int num) ? num : rec.Number;
                    worksheet.Cells[row, 3].Value = rec.LastName;
                    worksheet.Cells[row, 4].Value = rec.FirstName;
                    worksheet.Cells[row, 5].Value = includeGender ? rec.Gender : "";
                    worksheet.Cells[row, 6].Value = rec.BirthYear.HasValue ? (object)rec.BirthYear.Value : null; // ★ Возраст
                    worksheet.Cells[row, 7].Value = rec.Country ?? "";                                            // ★ Страна

                    for (int col = 8; col <= 22; col++)
                        worksheet.Cells[row, col].Value = "";

                    bool isTeam = !string.IsNullOrEmpty(rec.Format) &&
                                  rec.Format.IndexOf("команд", StringComparison.OrdinalIgnoreCase) >= 0;

                    // ★ Клуб — колонка 9
                    if (!string.IsNullOrEmpty(rec.Club))
                        worksheet.Cells[row, 9].Value = rec.Club;

                    // Категория — колонка 11 (кроме командных)
                    if (!isTeam && !string.IsNullOrEmpty(rec.Category))
                        worksheet.Cells[row, 11].Value = rec.Category;

                    // Время — колонка 17
                    worksheet.Cells[row, 17].Value = time;

                    // Статус — колонка 20
                    worksheet.Cells[row, 20].Value = statusDisplay;

                    // Команда — в колонку «Комментарий» (только для командных)
                    if (isTeam)
                        worksheet.Cells[row, 22].Value = rec.Category;

                    row++;
                }

                package.Save();
                Console.WriteLine($"Создан файл: {filePath}");
            }
        }

        private void WriteExcelFileFallback(List<ParticipantRecord> records, string filePath, string title, string date, bool includeGender)
        {
            // TODO: Реализация fallback
        }
    }
}
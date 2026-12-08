using OfficeOpenXml;
using SolidParcer.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace SolidParcer.Services
{
    public class ExcelImportService
    {
        public ImportedProtocol Import(string filePath)
        {
            if (!File.Exists(filePath))
                throw new FileNotFoundException($"Файл не найден: {filePath}");

            using var package = new ExcelPackage(new FileInfo(filePath));
            var ws = package.Workbook.Worksheets.FirstOrDefault();
            if (ws?.Dimension == null)
                throw new InvalidOperationException("Файл пуст или не содержит листов");

            // ★ Формат = имя файла без расширения
            string format = Path.GetFileNameWithoutExtension(filePath);

            string title = ws.Cells[1, 1].Text?.Trim() ?? "";

            // Дата из A2
            string date = ws.Cells[2, 1].Text?.Trim() ?? "";
            if (DateTime.TryParse(date, out var dt))
                date = dt.ToString("dd.MM.yyyy");

            int headerRow = FindHeaderRow(ws);
            if (headerRow < 0)
                throw new InvalidOperationException("Не найдена строка заголовков (Место/Номер/Фамилия/Имя)");

            var headers = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int col = 1; col <= ws.Dimension.Columns; col++)
            {
                string h = ws.Cells[headerRow, col].Text?.Trim() ?? "";
                if (!string.IsNullOrEmpty(h)) headers[h.ToLowerInvariant()] = col;
            }

            int idxPlace = GetCol(headers, "место", "place", "rank");
            int idxNumber = GetCol(headers, "номер", "number", "bib");
            int idxLastName = GetCol(headers, "фамилия", "lastname");
            int idxFirstName = GetCol(headers, "имя", "firstname");
            int idxGender = GetCol(headers, "пол", "gender");
            int idxBirthYear = GetCol(headers, "возраст", "birth", "birthyear");
            int idxCountry = GetCol(headers, "страна", "country");
            int idxCity = GetCol(headers, "город", "city");
            int idxClub = GetCol(headers, "клуб", "club", "team");
            int idxCategory = GetCol(headers, "категория", "category", "cat");
            int idxResult = GetCol(headers, "результат", "result", "time");
            int idxStatus = GetCol(headers, "статус", "status");

            var records = new List<ParticipantRecord>();
            for (int row = headerRow + 1; row <= ws.Dimension.Rows; row++)
            {
                string lastName = GetText(ws, row, idxLastName);
                string firstName = GetText(ws, row, idxFirstName);
                if (string.IsNullOrEmpty(lastName) && string.IsNullOrEmpty(firstName))
                    continue;

                string timeRaw = GetText(ws, row, idxResult);
                string statusRaw = GetText(ws, row, idxStatus);

                // ★ Правильное определение статуса
                string status;
                if (!string.IsNullOrEmpty(statusRaw))
                {
                    status = statusRaw.ToUpperInvariant() switch
                    {
                        "DNS" => "DNS",
                        "DNF" => "DNF",
                        "DSQ" => "DSQ",
                        "FINISHED" or "Q" or "FIN" => "finished",
                        _ => string.IsNullOrEmpty(timeRaw) ? "DNS" : "finished"
                    };
                }
                else
                {
                    status = string.IsNullOrEmpty(timeRaw) ? "DNS" : "finished";
                }

                var rec = new ParticipantRecord
                {
                    Place = GetText(ws, row, idxPlace),
                    Number = GetText(ws, row, idxNumber),
                    LastName = lastName,
                    FirstName = firstName,
                    Gender = GetText(ws, row, idxGender),
                    Country = GetText(ws, row, idxCountry),
                    Club = GetText(ws, row, idxClub),
                    Category = GetText(ws, row, idxCategory),
                    OfficialTime = status == "finished" ? timeRaw : "",
                    Status = status,
                    Format = format
                };

                string by = GetText(ws, row, idxBirthYear);
                if (!string.IsNullOrEmpty(by) && int.TryParse(by, out int year))
                    rec.BirthYear = year;

                // Если пол не указан — пробуем из категории
                if (string.IsNullOrEmpty(rec.Gender))
                    rec.Gender = DetectGenderFromCategory(rec.Category);

                records.Add(rec);
            }

            return new ImportedProtocol
            {
                Title = title,
                Date = date,
                Format = format,
                Records = records
            };
        }

        private static int FindHeaderRow(ExcelWorksheet ws)
        {
            int maxRow = Math.Min(ws.Dimension.Rows, 15);
            for (int row = 1; row <= maxRow; row++)
            {
                bool hasPlace = false, hasName = false;
                for (int col = 1; col <= Math.Min(ws.Dimension.Columns, 12); col++)
                {
                    string txt = ws.Cells[row, col].Text?.Trim().ToLowerInvariant() ?? "";
                    if (txt == "место" || txt == "place" || txt == "rank") hasPlace = true;
                    if (txt.Contains("фамилия") || txt == "имя" || txt.Contains("lastname")) hasName = true;
                }
                if (hasPlace && hasName) return row;
            }
            return -1;
        }

        private static int GetCol(Dictionary<string, int> headers, params string[] names)
        {
            foreach (var name in names)
                if (headers.TryGetValue(name, out int idx)) return idx;
            foreach (var kv in headers)
                foreach (var name in names)
                    if (kv.Key.Contains(name) || name.Contains(kv.Key))
                        return kv.Value;
            return -1;
        }

        private static string GetText(ExcelWorksheet ws, int row, int col)
        {
            if (col < 0) return "";
            try { return ws.Cells[row, col].Text?.Trim() ?? ""; }
            catch { return ""; }
        }

        private static string DetectGenderFromCategory(string category)
        {
            if (string.IsNullOrWhiteSpace(category)) return "";
            string upper = category.ToUpperInvariant();

            string[] female =
            {
                "WOMEN","WOMAN","FEMALE","LADIES","GIRLS","GIRL",
                "ЖЕН","ЖЕНИ","ЖЕНЩИНЫ","ЖЕНЩИНА","ДАМ","ЛЕДИ","ДЕВУШ","ДЕВОЧ"
            };
            foreach (var f in female)
                if (upper.Contains(f)) return "Ж";

            string[] male =
            {
                "MEN","MAN","MALE","BOYS","BOY",
                "МУЖ","МЪЖ","МУЖЧИНЫ","МУЖЧИНА","ЮНОШ","МАЛЧ","ПАРН","МАЛЬЧ"
            };
            foreach (var m in male)
                if (upper.Contains(m)) return "М";

            // Одиночная М/Ж/M/F/W в конце (напр. "40-44 М", "40-44 W")
            if (Regex.IsMatch(upper, @"(^|[\s\.,\-])М$")) return "М";
            if (Regex.IsMatch(upper, @"(^|[\s\.,\-])Ж$")) return "Ж";
            if (Regex.IsMatch(upper, @"(^|[\s\.,\-])M$")) return "М";
            if (Regex.IsMatch(upper, @"(^|[\s\.,\-])[FW]$")) return "Ж";

            return "";
        }
    }

    public class ImportedProtocol
    {
        public string Title { get; set; }
        public string Date { get; set; }
        public string Format { get; set; }
        public List<ParticipantRecord> Records { get; set; } = new List<ParticipantRecord>();
    }
}
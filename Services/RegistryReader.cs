using System.IO;
using ClosedXML.Excel;
using LinkRegistrySync.Models;
using System.Collections.Generic;

namespace LinkRegistrySync.Services
{
    public static class RegistryReader
    {
        public static List<LinkEntry> Read(string excelPath)
        {
            var result = new List<LinkEntry>();

            using var stream = new FileStream(excelPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var workbook = new XLWorkbook(stream);
            var worksheet = workbook.Worksheets.First();

            // Пропускаем первую строку (заголовки)
            foreach (var row in worksheet.RowsUsed().Skip(1))
            {
                string path = row.Cell(1).GetString().Trim();
                string workset = row.Cell(2).GetString().Trim();
                string positioning = row.Cell(3).GetString().Trim();

                if (!string.IsNullOrWhiteSpace(path))
                {
                    result.Add(new LinkEntry(path, workset, positioning));
                }
            }

            return result;
        }
    }
}
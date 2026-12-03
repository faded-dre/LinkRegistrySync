using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using ClosedXML.Excel;
using Microsoft.Win32;

namespace LinkRegistrySync.Commands
{
    [Transaction(TransactionMode.ReadOnly)]
    public class ExportLinksCommand : IExternalCommand
    {
        private const string DefaultRevitServerHost = "192.168.0.21";
        private const string DefaultLocalPrefix = @"X:\";
        private const string DefaultServerPrefix = @"Z:\";

        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            Document doc = commandData.Application.ActiveUIDocument.Document;

            var linkTypes = new FilteredElementCollector(doc)
                .OfClass(typeof(RevitLinkType))
                .Cast<RevitLinkType>()
                .Where(lt => !lt.IsNestedLink)
                .ToList();

            if (linkTypes.Count == 0)
            {
                TaskDialog.Show("Экспорт связей", "В текущей модели нет корневых RVT-связей.");
                return Result.Succeeded;
            }

            // 1. Сохранение Excel-реестра из встроенного шаблона
            var saveXlsxDialog = new SaveFileDialog
            {
                Filter = "Excel Files (*.xlsx)|*.xlsx",
                FileName = $"{Path.GetFileNameWithoutExtension(doc.Title)}_Реестр_связей.xlsx",
                Title = "Сохранить реестр связей (.xlsx)"
            };

            if (saveXlsxDialog.ShowDialog() != true)
                return Result.Cancelled;

            var exportedPaths = new List<string>();

            try
            {
                ExportToExcelFromTemplate(doc, linkTypes, saveXlsxDialog.FileName, exportedPaths);
            }
            catch (Exception ex)
            {
                TaskDialog.Show("Ошибка экспорта", $"Не удалось сформировать таблицу:\n{ex.Message}");
                return Result.Failed;
            }

            // 2. Создание .bat файла для Navisworks с переводом путей под сервер
            var askBat = new TaskDialog("Батч-скрипт Navisworks")
            {
                MainInstruction = "Создать .bat файл для запуска на сервере?",
                MainContent = $"Сервер Revit Server: {DefaultRevitServerHost}\nЗамена префикса: {DefaultLocalPrefix} -> {DefaultServerPrefix}",
                CommonButtons = TaskDialogCommonButtons.Yes | TaskDialogCommonButtons.No
            };

            string? batPath = null;
            if (askBat.Show() == TaskDialogResult.Yes)
            {
                var saveBatDialog = new SaveFileDialog
                {
                    Filter = "Batch Script (*.bat)|*.bat",
                    FileName = "Navisworks_Batch_Server.bat",
                    Title = "Сохранить батч-скрипт для Navisworks"
                };

                if (saveBatDialog.ShowDialog() == true)
                {
                    batPath = saveBatDialog.FileName;
                    WriteNavisworksBatch(
                        batPath,
                        exportedPaths,
                        DefaultRevitServerHost,
                        DefaultLocalPrefix,
                        DefaultServerPrefix);
                }
            }

            string msg = $"Экспортировано связей: {exportedPaths.Count}\nТаблица: {saveXlsxDialog.FileName}";
            if (!string.IsNullOrEmpty(batPath))
                msg += $"\nБатч-скрипт: {batPath}";

            TaskDialog.Show("Готово", msg);
            return Result.Succeeded;
        }

        private static void ExportToExcelFromTemplate(
            Document doc,
            List<RevitLinkType> linkTypes,
            string outputPath,
            List<string> exportedPaths)
        {
            Assembly asm = Assembly.GetExecutingAssembly();
            string? resourceName = asm.GetManifestResourceNames()
                .FirstOrDefault(n => n.EndsWith("Revit_Link_Registry_Template.xlsx", StringComparison.OrdinalIgnoreCase));

            if (resourceName == null)
                throw new FileNotFoundException("Встроенный шаблон Revit_Link_Registry_Template.xlsx не найден в ресурсах сборки.");

            using Stream? templateStream = asm.GetManifestResourceStream(resourceName);
            using var workbook = new XLWorkbook(templateStream);
            var ws = workbook.Worksheets.First();

            // Очищаем содержимое строк начиная со 2-й, сохраняя форматирование и валидацию
            int lastRow = ws.LastRowUsed()?.RowNumber() ?? 2;
            for (int r = 2; r <= Math.Max(lastRow, 30); r++)
            {
                ws.Range(r, 1, r, 4).Clear(XLClearOptions.Contents);
            }

            // Собираем экземпляры связей для определения рабочего набора и позиционирования
            var instancesByTypeId = new FilteredElementCollector(doc)
                .OfClass(typeof(RevitLinkInstance))
                .Cast<RevitLinkInstance>()
                .GroupBy(i => i.GetTypeId())
                .ToDictionary(g => g.Key, g => g.First());

            int rowIndex = 2;
            foreach (var lt in linkTypes)
            {
                string path = GetLinkPath(lt);
                instancesByTypeId.TryGetValue(lt.Id, out RevitLinkInstance? inst);

                string worksetName = GetWorksetName(doc, inst ?? (Element)lt);
                string positioning = (inst != null && inst.GetTotalTransform().IsIdentity)
                    ? "Origin"
                    : "Shared";

                ws.Cell(rowIndex, 1).Value = path;
                ws.Cell(rowIndex, 2).Value = worksetName;
                ws.Cell(rowIndex, 3).Value = positioning;
                ws.Cell(rowIndex, 4).Value = $"{lt.Name} ({lt.GetLinkedFileStatus()})";

                if (!string.IsNullOrWhiteSpace(path))
                    exportedPaths.Add(path);

                rowIndex++;
            }

            workbook.SaveAs(outputPath);
        }

        private static string GetLinkPath(RevitLinkType lt)
        {
            try
            {
                ExternalFileReference extRef = lt.GetExternalFileReference();
                if (extRef == null)
                    return string.Empty;

                ModelPath? mp = extRef.GetAbsolutePath();
                if (mp != null && !mp.Empty)
                    return ModelPathUtils.ConvertModelPathToUserVisiblePath(mp);
            }
            catch { }

            return string.Empty;
        }

        private static string GetWorksetName(Document doc, Element? elem)
        {
            if (!doc.IsWorkshared || elem == null)
                return string.Empty;

            Parameter? p = elem.get_Parameter(BuiltInParameter.ELEM_PARTITION_PARAM);
            if (p == null)
                return string.Empty;

            WorksetId wsId = new WorksetId(p.AsInteger());
            Workset? ws = new FilteredWorksetCollector(doc)
                .OfKind(WorksetKind.UserWorkset)
                .FirstOrDefault(w => w.Id == wsId);

            return ws?.Name ?? string.Empty;
        }

        private static void WriteNavisworksBatch(
            string batPath,
            List<string> paths,
            string revitServerHost,
            string localPrefix,
            string serverPrefix)
        {
            var sb = new StringBuilder();
            sb.AppendLine("@echo off");
            sb.AppendLine("chcp 65001 >nul");
            sb.AppendLine($"REM Автоматически сгенерированный батч-скрипт для Navisworks (Revit Server: {revitServerHost})");
            sb.AppendLine($"REM Преобразование локального префикса [{localPrefix}] и RSN://{revitServerHost}/ в [{serverPrefix}]");
            sb.AppendLine();

            foreach (var rawPath in paths)
            {
                string serverPath = ConvertToServerPath(rawPath, localPrefix, serverPrefix);
                sb.AppendLine($"REM Исходный путь: {rawPath}");
                sb.AppendLine($"echo Processing: \"{serverPath}\"");
            }

            sb.AppendLine();
            sb.AppendLine("pause");
            File.WriteAllText(batPath, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }

        private static string ConvertToServerPath(string rawPath, string localPrefix, string serverPrefix)
        {
            if (string.IsNullOrWhiteSpace(rawPath))
                return string.Empty;

            if (rawPath.StartsWith("RSN://", StringComparison.OrdinalIgnoreCase))
            {
                // RSN://192.168.0.21/Папка/Файл.rvt -> serverPrefix\Папка\Файл.rvt
                string withoutScheme = rawPath.Substring("RSN://".Length).Replace('/', '\\');
                int firstSlash = withoutScheme.IndexOf('\\');
                string relativePart = firstSlash >= 0 ? withoutScheme.Substring(firstSlash + 1) : withoutScheme;
                return Path.Combine(serverPrefix, relativePart);
            }

            if (!string.IsNullOrEmpty(localPrefix) &&
                rawPath.StartsWith(localPrefix, StringComparison.OrdinalIgnoreCase))
            {
                return serverPrefix + rawPath.Substring(localPrefix.Length);
            }

            return rawPath;
        }
    }
}
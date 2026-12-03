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
    public class ExportExcelLinksCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            Document doc = commandData.Application.ActiveUIDocument.Document;
            List<RevitLinkType> linkTypes = LinkExportHelper.GetRootLinkTypes(doc);

            if (linkTypes.Count == 0)
            {
                TaskDialog.Show("Экспорт в Excel", "В текущей модели нет корневых RVT-связей.");
                return Result.Succeeded;
            }

            var saveDialog = new SaveFileDialog
            {
                Filter = "Excel Files (*.xlsx)|*.xlsx",
                FileName = $"{Path.GetFileNameWithoutExtension(doc.Title)}_Реестр_связей.xlsx",
                Title = "Сохранить реестр связей (.xlsx)"
            };

            if (saveDialog.ShowDialog() != true)
                return Result.Cancelled;

            try
            {
                int count = LinkExportHelper.ExportToExcel(doc, linkTypes, saveDialog.FileName);
                TaskDialog.Show("Экспорт в Excel", $"Экспортировано связей: {count}\nФайл: {saveDialog.FileName}");
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                TaskDialog.Show("Ошибка экспорта", $"Не удалось сформировать таблицу:\n{ex.Message}");
                return Result.Failed;
            }
        }
    }

    [Transaction(TransactionMode.ReadOnly)]
    public class ExportBatchLinksCommand : IExternalCommand
    {
        private const string DefaultRealBase = @"K:\ПРОЕКТ 1 (Y)\ОБЪЕКТЫ\2026\10. СОПКА\07_РД";
        private const string NavisRunnerPath = @"C:\Program Files\Autodesk\Navisworks Manage 2025\FileToolsTaskRunner.exe";

        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            Document doc = commandData.Application.ActiveUIDocument.Document;
            List<RevitLinkType> linkTypes = LinkExportHelper.GetRootLinkTypes(doc);

            if (linkTypes.Count == 0)
            {
                TaskDialog.Show("Экспорт .bat", "В текущей модели нет корневых RVT-связей.");
                return Result.Succeeded;
            }

            List<string> rawPaths = linkTypes
                .Select<RevitLinkType, string>(lt => LinkExportHelper.GetLinkPath(lt))
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (rawPaths.Count == 0)
            {
                TaskDialog.Show("Экспорт .bat", "Не удалось определить пути ни для одной связи.");
                return Result.Succeeded;
            }

            string cleanTitle = SanitizeFileName(Path.GetFileNameWithoutExtension(doc.Title));
            var saveDialog = new SaveFileDialog
            {
                Filter = "Batch Script (*.bat)|*.bat",
                FileName = $"Navisworks_{cleanTitle}.bat",
                Title = "Сохранить батч-скрипт для Navisworks"
            };

            if (saveDialog.ShowDialog() != true)
                return Result.Cancelled;

            try
            {
                LinkExportHelper.WriteNavisworksBatch(
                    saveDialog.FileName,
                    cleanTitle,
                    DefaultRealBase,
                    NavisRunnerPath,
                    rawPaths);

                TaskDialog.Show(
                    "Экспорт .bat",
                    $"Добавлено связей: {rawPaths.Count}\nREAL_BASE: {DefaultRealBase}\nФайл: {saveDialog.FileName}");
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                TaskDialog.Show("Ошибка экспорта .bat", $"Не удалось создать скрипт:\n{ex.Message}");
                return Result.Failed;
            }
        }

        private static string SanitizeFileName(string name)
        {
            foreach (char invalid in Path.GetInvalidFileNameChars())
                name = name.Replace(invalid, '_');
            return string.IsNullOrWhiteSpace(name) ? "Model" : name;
        }
    }

    internal static class LinkExportHelper
    {
        public static List<RevitLinkType> GetRootLinkTypes(Document doc)
        {
            return new FilteredElementCollector(doc)
                .OfClass(typeof(RevitLinkType))
                .Cast<RevitLinkType>()
                .Where(lt => !lt.IsNestedLink)
                .ToList();
        }

        public static int ExportToExcel(Document doc, List<RevitLinkType> linkTypes, string outputPath)
        {
            Assembly asm = Assembly.GetExecutingAssembly();
            string? resourceName = asm.GetManifestResourceNames()
                .FirstOrDefault(n => n.EndsWith("Revit_Link_Registry_Template.xlsx", StringComparison.OrdinalIgnoreCase));

            if (resourceName == null)
                throw new FileNotFoundException("Встроенный шаблон Revit_Link_Registry_Template.xlsx не найден в ресурсах сборки.");

            using Stream? templateStream = asm.GetManifestResourceStream(resourceName);
            using var workbook = new XLWorkbook(templateStream);
            var ws = workbook.Worksheets.First();

            int lastRow = ws.LastRowUsed()?.RowNumber() ?? 2;
            for (int r = 2; r <= Math.Max(lastRow, 30); r++)
            {
                ws.Range(r, 1, r, 4).Clear(XLClearOptions.Contents);
            }

            var instancesByTypeId = new FilteredElementCollector(doc)
                .OfClass(typeof(RevitLinkInstance))
                .Cast<RevitLinkInstance>()
                .GroupBy(i => i.GetTypeId())
                .ToDictionary(g => g.Key, g => g.First());

            int rowIndex = 2;
            int exported = 0;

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

                exported++;
                rowIndex++;
            }

            workbook.SaveAs(outputPath);
            return exported;
        }

        public static string GetLinkPath(RevitLinkType lt)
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

        public static void WriteNavisworksBatch(
            string batPath,
            string nwdCustomName,
            string realBase,
            string navisRunnerPath,
            List<string> rawPaths)
        {
            string normalizedBase = realBase.TrimEnd('\\');
            var wPaths = new List<string>();
            var nwcFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (string raw in rawPaths)
            {
                string mapped = MapToSubstDrive(raw, normalizedBase);
                wPaths.Add(mapped);

                string? dir = Path.GetDirectoryName(mapped);
                if (!string.IsNullOrWhiteSpace(dir))
                    nwcFolders.Add(dir);
            }

            var sb = new StringBuilder();
            sb.AppendLine("@echo off");
            sb.AppendLine("chcp 65001 > nul");
            sb.AppendLine(":: Включаем расширенную обработку переменных для функции фильтрации");
            sb.AppendLine("setlocal enabledelayedexpansion");
            sb.AppendLine();
            sb.AppendLine(":: =====================================================================");
            sb.AppendLine(":: БЛОК 0: НАСТРОЙКИ ИМЕНИ ФАЙЛА");
            sb.AppendLine(":: =====================================================================");
            sb.AppendLine(":: 1. Имя NWD файла (без даты и без .nwd)");
            sb.AppendLine($"set \"NWD_CUSTOM_NAME={nwdCustomName}\"");
            sb.AppendLine();
            sb.AppendLine(":: 2. Получаем текущую дату в формате YYYYMMDD");
            sb.AppendLine("for /f \"tokens=2 delims==\" %%I in ('wmic os get localdatetime /value') do set datetime=%%I");
            sb.AppendLine("set \"CURRENT_DATE=%datetime:~0,8%\"");
            sb.AppendLine();
            sb.AppendLine(":: 3. Формируем итоговое имя файла");
            sb.AppendLine("set \"FINAL_NWD_NAME=%CURRENT_DATE%_%NWD_CUSTOM_NAME%.nwd\"");
            sb.AppendLine();
            sb.AppendLine(":: =====================================================================");
            sb.AppendLine(":: БЛОК 1: НАСТРОЙКИ ПУТЕЙ И ОБХОД ЛИМИТА 260 СИМВОЛОВ");
            sb.AppendLine(":: =====================================================================");
            sb.AppendLine($"set \"REAL_BASE={normalizedBase}\"");
            sb.AppendLine();
            sb.AppendLine(":: 1. Отмонтируем диск W:, если он завис после прошлого сбоя");
            sb.AppendLine("subst W: /d >nul 2>&1");
            sb.AppendLine();
            sb.AppendLine(":: 2. Проверяем, видит ли скрипт исходную папку");
            sb.AppendLine("if not exist \"%REAL_BASE%\\\" (");
            sb.AppendLine("    echo [ОШИБКА] Исходная папка не найдена:");
            sb.AppendLine("    echo \"%REAL_BASE%\"");
            sb.AppendLine("    echo.");
            sb.AppendLine("    echo Возможные причины:");
            sb.AppendLine("    echo 1. Нет доступа к базовой папке на сервере");
            sb.AppendLine("    echo 2. Скрипт сохранен не в той кодировке. Сохраните файл в кодировке \"UTF-8\".");
            sb.AppendLine("    echo.");
            sb.AppendLine("    pause");
            sb.AppendLine("    exit /b");
            sb.AppendLine(")");
            sb.AppendLine();
            sb.AppendLine(":: 3. Создаем виртуальный диск W:");
            sb.AppendLine("subst W: \"%REAL_BASE%\"");
            sb.AppendLine();
            sb.AppendLine(":: 4. Проверяем, успешно ли создался диск");
            sb.AppendLine("if not exist W:\\ (");
            sb.AppendLine("    echo [ОШИБКА] Не удалось создать виртуальный диск W:. Возможно, буква W уже занята системой.");
            sb.AppendLine("    pause");
            sb.AppendLine("    exit /b");
            sb.AppendLine(")");
            sb.AppendLine();
            sb.AppendLine("set \"BASE_DIR=W:\"");
            sb.AppendLine();
            sb.AppendLine(":: Папка для NWC файлов (вспомогательная)");
            sb.AppendLine("set \"UNC_DEST=%BASE_DIR%\\0. ОБЩИЕ ПАПКИ РД\\3. SHARED МОДЕЛИ\\0. ОБЩАЯ МОДЕЛЬ\\1. NWC\\2. МФЦ\"");
            sb.AppendLine("if not exist \"%UNC_DEST%\" mkdir \"%UNC_DEST%\"");
            sb.AppendLine();
            sb.AppendLine(":: Папка для готового NWD файла (конечная)");
            sb.AppendLine("set \"NWD_DEST=%BASE_DIR%\\0. ОБЩИЕ ПАПКИ РД\\3. SHARED МОДЕЛИ\\0. ОБЩАЯ МОДЕЛЬ\\3. NWD\\2. МФЦ\"");
            sb.AppendLine("if not exist \"%NWD_DEST%\" mkdir \"%NWD_DEST%\"");
            sb.AppendLine();
            sb.AppendLine($"set \"NAVIS_RUNNER={navisRunnerPath}\"");
            sb.AppendLine();
            sb.AppendLine(":: =====================================================================");
            sb.AppendLine(":: БЛОК 2: ФОРМИРОВАНИЕ СПИСКА (Функция отсева бэкапов)");
            sb.AppendLine(":: =====================================================================");
            sb.AppendLine("type nul > \"%~dp0rvt_list.txt\"");
            sb.AppendLine();

            foreach (string wPath in wPaths)
            {
                sb.AppendLine($"call :AddFiles \"{wPath}\"");
            }

            sb.AppendLine();
            sb.AppendLine("goto :RunNavisworks");
            sb.AppendLine();
            sb.AppendLine(":: --- УМНАЯ ФУНКЦИЯ ОТСЕВА БЭКАПОВ ---");
            sb.AppendLine(":AddFiles");
            sb.AppendLine("for %%F in (%1) do (");
            sb.AppendLine("    set \"fname=%%~nF\"");
            sb.AppendLine("    if \"!fname:.00=!\"==\"!fname!\" (");
            sb.AppendLine("        echo %%~fF >> \"%~dp0rvt_list.txt\"");
            sb.AppendLine("    )");
            sb.AppendLine(")");
            sb.AppendLine("exit /b");
            sb.AppendLine(":: -----------------------------------");
            sb.AppendLine();
            sb.AppendLine(":RunNavisworks");
            sb.AppendLine(":: =====================================================================");
            sb.AppendLine(":: БЛОК 3: ЗАПУСК В NAVISWORKS");
            sb.AppendLine(":: =====================================================================");
            sb.AppendLine("echo Запуск генерации NWD...");
            sb.AppendLine("start /wait \"\" \"%NAVIS_RUNNER%\" /i \"%~dp0rvt_list.txt\" /of \"%NWD_DEST%\\%FINAL_NWD_NAME%\" /log \"%~dp0navis_log.txt\"");
            sb.AppendLine();
            sb.AppendLine(":: =====================================================================");
            sb.AppendLine(":: БЛОК 4: ИЗВЛЕЧЕНИЕ СГЕНЕРИРОВАННЫХ NWC ФАЙЛОВ");
            sb.AppendLine(":: =====================================================================");

            foreach (string folder in nwcFolders)
            {
                string nwcWildcard = Path.Combine(folder, "*.nwc");
                sb.AppendLine($"for /f \"delims=\" %%G in ('dir /b /s \"{nwcWildcard}\" 2^>nul') do move /Y \"%%G\" \"%UNC_DEST%\" >nul");
            }

            sb.AppendLine();
            sb.AppendLine(":: =====================================================================");
            sb.AppendLine(":: БЛОК 5: АРХИВАЦИЯ ПРОШЛЫХ ВЕРСИЙ NWD");
            sb.AppendLine(":: =====================================================================");
            sb.AppendLine("echo Архивация старых файлов NWD...");
            sb.AppendLine("set \"ARCHIVE_DIR=%NWD_DEST%\\Архив\"");
            sb.AppendLine("if not exist \"%ARCHIVE_DIR%\" mkdir \"%ARCHIVE_DIR%\"");
            sb.AppendLine();
            sb.AppendLine("for %%A in (\"%NWD_DEST%\\*.nwd\") do (");
            sb.AppendLine("    if /I not \"%%~nxA\"==\"%FINAL_NWD_NAME%\" (");
            sb.AppendLine("        move /Y \"%%A\" \"%ARCHIVE_DIR%\\\" >nul");
            sb.AppendLine("    )");
            sb.AppendLine(")");
            sb.AppendLine();
            sb.AppendLine(":: =====================================================================");
            sb.AppendLine(":: БЛОК 6: ОЧИСТКА И УДАЛЕНИЕ ВИРТУАЛЬНОГО ДИСКА");
            sb.AppendLine(":: =====================================================================");
            sb.AppendLine("del \"%~dp0rvt_list.txt\"");
            sb.AppendLine("subst W: /d");
            sb.AppendLine("echo Готово!");

            File.WriteAllText(batPath, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }

        private static string MapToSubstDrive(string rawPath, string normalizedBase)
        {
            string cleanRaw = rawPath.Trim();

            if (cleanRaw.StartsWith("RSN://", StringComparison.OrdinalIgnoreCase))
            {
                string withoutScheme = cleanRaw.Substring("RSN://".Length).Replace('/', '\\');
                int firstSlash = withoutScheme.IndexOf('\\');
                string rel = firstSlash >= 0 ? withoutScheme.Substring(firstSlash + 1) : withoutScheme;
                return @"W:\" + rel.TrimStart('\\');
            }

            if (cleanRaw.StartsWith(normalizedBase + @"\", StringComparison.OrdinalIgnoreCase))
            {
                string rel = cleanRaw.Substring(normalizedBase.Length).TrimStart('\\');
                return @"W:\" + rel;
            }

            if (cleanRaw.Length >= 3 && cleanRaw[1] == ':' && (cleanRaw[2] == '\\' || cleanRaw[2] == '/'))
            {
                string relFromDrive = cleanRaw.Substring(3).Replace('/', '\\');
                const string marker = @"07_РД\";
                int idx = relFromDrive.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
                if (idx >= 0)
                {
                    string afterMarker = relFromDrive.Substring(idx + marker.Length);
                    return @"W:\" + afterMarker;
                }
            }

            return cleanRaw;
        }
    }
}
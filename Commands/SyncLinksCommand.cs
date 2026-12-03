using System.IO;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using LinkRegistrySync.Models;
using LinkRegistrySync.Services;
using Microsoft.Win32;

namespace LinkRegistrySync.Commands
{
    [Transaction(TransactionMode.Manual)]
    public class SyncLinksCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            Document doc = commandData.Application.ActiveUIDocument.Document;

            var dialog = new OpenFileDialog
            {
                Filter = "Excel Files (*.xlsx)|*.xlsx",
                Title = "Выберите реестр актуальных связей"
            };

            if (dialog.ShowDialog() != true)
                return Result.Cancelled;

            List<LinkEntry> registry;
            try
            {
                registry = RegistryReader.Read(dialog.FileName);
            }
            catch (Exception ex)
            {
                TaskDialog.Show("Ошибка чтения", $"Не удалось прочитать таблицу:\n{ex.Message}");
                return Result.Failed;
            }

            string currentFileName = GetCurrentModelFileName(doc);
            var registryByFileName = new Dictionary<string, LinkEntry>(StringComparer.OrdinalIgnoreCase);
            var errors = new List<string>();

            foreach (var entry in registry)
            {
                string fileName = Path.GetFileName(entry.FilePath);

                // Пропускаем текущую открытую модель
                if (!string.IsNullOrEmpty(currentFileName) &&
                    fileName.Equals(currentFileName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (!File.Exists(entry.FilePath))
                {
                    errors.Add($"Файл не найден: {entry.FilePath}");
                    continue;
                }

                registryByFileName[fileName] = entry;
            }

            int addedCount = 0;
            int deletedCount = 0;

            using (Transaction tx = new Transaction(doc, "Синхронизация связей по реестру"))
            {
                tx.Start();

                var worksets = doc.IsWorkshared
                    ? new FilteredWorksetCollector(doc)
                        .OfKind(WorksetKind.UserWorkset)
                        .ToDictionary(w => w.Name, w => w.Id, StringComparer.OrdinalIgnoreCase)
                    : new Dictionary<string, WorksetId>();

                var existingLinkTypes = new FilteredElementCollector(doc)
                    .OfClass(typeof(RevitLinkType))
                    .Cast<RevitLinkType>()
                    .Where(lt => !lt.IsNestedLink)
                    .ToList();

                var existingMap = new Dictionary<string, RevitLinkType>(StringComparer.OrdinalIgnoreCase);

                // 1. Удаление связей, которых нет в реестре
                foreach (var linkType in existingLinkTypes)
                {
                    string fileName = linkType.Name;
                    if (!registryByFileName.ContainsKey(fileName))
                    {
                        try
                        {
                            doc.Delete(linkType.Id);
                            deletedCount++;
                        }
                        catch (Exception ex)
                        {
                            errors.Add($"Не удалось удалить {fileName}: {ex.Message}");
                        }
                    }
                    else
                    {
                        existingMap[fileName] = linkType;
                    }
                }

                // 2. Загрузка новых связей и распределение по рабочим наборам
                foreach (var kvp in registryByFileName)
                {
                    string fileName = kvp.Key;
                    LinkEntry entry = kvp.Value;

                    WorksetId? targetWorksetId = null;
                    if (doc.IsWorkshared && !string.IsNullOrWhiteSpace(entry.WorksetName))
                    {
                        if (!worksets.TryGetValue(entry.WorksetName, out WorksetId? wsId))
                        {
                            Workset newWs = Workset.Create(doc, entry.WorksetName);
                            wsId = newWs.Id;
                            worksets[entry.WorksetName] = wsId;
                        }
                        targetWorksetId = wsId;
                    }

                    RevitLinkType linkType;
                    RevitLinkInstance? linkInstance = null;

                    if (existingMap.TryGetValue(fileName, out var existingType))
                    {
                        linkType = existingType;
                        linkInstance = new FilteredElementCollector(doc)
                            .OfClass(typeof(RevitLinkInstance))
                            .Cast<RevitLinkInstance>()
                            .FirstOrDefault(i => i.GetTypeId() == linkType.Id);
                    }
                    else
                    {
                        try
                        {
                            ModelPath modelPath = ModelPathUtils.ConvertUserVisiblePathToModelPath(entry.FilePath);
                            var options = new RevitLinkOptions(relative: false);
                            LinkLoadResult loadResult = RevitLinkType.Create(doc, modelPath, options);

                            if (loadResult.LoadResult != LinkLoadResultType.LinkLoaded)
                            {
                                errors.Add($"Ошибка загрузки {fileName}: {loadResult.LoadResult}");
                                continue;
                            }

                            linkType = (RevitLinkType)doc.GetElement(loadResult.ElementId);
                            ImportPlacement placement = entry.Positioning.Equals("Shared", StringComparison.OrdinalIgnoreCase)
                                ? ImportPlacement.Shared
                                : ImportPlacement.Origin;

                            try
                            {
                                linkInstance = RevitLinkInstance.Create(doc, linkType.Id, placement);
                            }
                            catch (Autodesk.Revit.Exceptions.InvalidOperationException)
                            {
                                linkInstance = RevitLinkInstance.Create(doc, linkType.Id, ImportPlacement.Origin);
                                errors.Add($"{fileName}: общие координаты не настроены, вставлено по Origin.");
                            }

                            linkInstance.Pinned = true;
                            addedCount++;
                        }
                        catch (Exception ex)
                        {
                            errors.Add($"Сбой при добавлении {fileName}: {ex.Message}");
                            continue;
                        }
                    }

                    if (targetWorksetId != null)
                    {
                        SetWorkset(linkType, targetWorksetId);
                        if (linkInstance != null)
                            SetWorkset(linkInstance, targetWorksetId);
                    }
                }

                tx.Commit();
            }

            string report = $"Загружено связей: {addedCount}\nУдалено лишних: {deletedCount}";
            if (errors.Count > 0)
                report += "\n\nПредупреждения:\n" + string.Join("\n", errors);

            TaskDialog.Show("Синхронизация завершена", report);
            return Result.Succeeded;
        }

        private static string GetCurrentModelFileName(Document doc)
        {
            if (doc.IsWorkshared)
            {
                ModelPath? centralPath = doc.GetWorksharingCentralModelPath();
                if (centralPath != null && !centralPath.Empty)
                {
                    string visiblePath = ModelPathUtils.ConvertModelPathToUserVisiblePath(centralPath);
                    return Path.GetFileName(visiblePath);
                }
            }

            return string.IsNullOrEmpty(doc.PathName)
                ? string.Empty
                : Path.GetFileName(doc.PathName);
        }

        private static void SetWorkset(Element elem, WorksetId worksetId)
        {
            Parameter param = elem.get_Parameter(BuiltInParameter.ELEM_PARTITION_PARAM);
            if (param != null && !param.IsReadOnly)
            {
                param.Set(worksetId.IntegerValue);
            }
        }
    }
}
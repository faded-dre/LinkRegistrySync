using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using LinkRegistrySync.Models;
using LinkRegistrySync.Views;

namespace LinkRegistrySync.Commands
{
    [Transaction(TransactionMode.Manual)]
    public class SyncLinksCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            Document doc = commandData.Application.ActiveUIDocument.Document;

            var existingLinks = new FilteredElementCollector(doc)
                .OfClass(typeof(RevitLinkType))
                .Cast<RevitLinkType>()
                .Where(lt => !lt.IsNestedLink)
                .ToList();

            var existingByFileName = new Dictionary<string, RevitLinkType>(StringComparer.OrdinalIgnoreCase);
            foreach (var lt in existingLinks)
            {
                string existingName = GetLinkFileName(lt);
                if (!string.IsNullOrEmpty(existingName) && !existingByFileName.ContainsKey(existingName))
                    existingByFileName[existingName] = lt;
            }

            var projectWorksets = doc.IsWorkshared
                ? new FilteredWorksetCollector(doc)
                    .OfKind(WorksetKind.UserWorkset)
                    .Select(w => w.Name)
                    .ToList()
                : new List<string>();

            var window = new LinkManagerWindow(existingByFileName.Keys, projectWorksets);
            if (window.ShowDialog() != true)
                return Result.Cancelled;

            List<LinkEntry> entries = window.SelectedEntries;
            HashSet<string> linksToDelete = window.LinksToDelete;

            int addedCount = 0;
            int updatedCount = 0;
            int deletedCount = 0;
            var warnings = new List<string>();

            using (var tx = new Transaction(doc, "Синхронизация связей по реестру"))
            {
                tx.Start();

                // 1. Удаляем только те лишние связи, которые пользователь отметил в окне
                foreach (string linkNameToDelete in linksToDelete)
                {
                    if (existingByFileName.TryGetValue(linkNameToDelete, out RevitLinkType? ltToDelete))
                    {
                        try
                        {
                            doc.Delete(ltToDelete.Id);
                            deletedCount++;
                        }
                        catch (Exception ex)
                        {
                            warnings.Add($"Не удалось удалить {linkNameToDelete}: {ex.Message}");
                        }
                    }
                }

                // 2. Добавление новых и обновление существующих связей
                foreach (var entry in entries)
                {
                    if (string.IsNullOrWhiteSpace(entry.FilePath))
                        continue;

                    string filePath = entry.FilePath.Trim();
                    string fileName = ExtractFileName(filePath);
                    bool isRsn = filePath.StartsWith("RSN://", StringComparison.OrdinalIgnoreCase);

                    if (!isRsn && !File.Exists(filePath))
                    {
                        warnings.Add($"Файл не найден: {filePath}");
                        continue;
                    }

                    WorksetId? targetWsId = null;
                    if (doc.IsWorkshared && !string.IsNullOrWhiteSpace(entry.WorksetName))
                    {
                        targetWsId = GetOrCreateWorkset(doc, entry.WorksetName.Trim());
                    }

                    // Если связь уже есть в проекте — обновляем рабочий набор и перезагружаем
                    if (existingByFileName.TryGetValue(fileName, out RevitLinkType? existingType))
                    {
                        try
                        {
                            if (targetWsId != null)
                                AssignWorksetToLink(doc, existingType, targetWsId);

                            existingType.Reload();
                            updatedCount++;
                        }
                        catch (Exception ex)
                        {
                            warnings.Add($"Ошибка обновления {fileName}: {ex.Message}");
                        }
                        continue;
                    }

                    // Новая связь
                    try
                    {
                        ModelPath modelPath = ModelPathUtils.ConvertUserVisiblePathToModelPath(filePath);
                        var options = new RevitLinkOptions(false);
                        LinkLoadResult loadResult = RevitLinkType.Create(doc, modelPath, options);

                        if (loadResult.LoadResult != LinkLoadResultType.LinkLoaded)
                        {
                            warnings.Add($"Связь {fileName} не загружена ({loadResult.LoadResult}).");
                            continue;
                        }

                        bool useShared = !string.Equals(
                            entry.Positioning?.Trim(),
                            "Origin",
                            StringComparison.OrdinalIgnoreCase);

                        RevitLinkInstance? instance;
                        if (useShared)
                        {
                            try
                            {
                                instance = RevitLinkInstance.Create(doc, loadResult.ElementId, ImportPlacement.Shared);
                            }
                            catch
                            {
                                instance = RevitLinkInstance.Create(doc, loadResult.ElementId, ImportPlacement.Origin);
                                warnings.Add($"{fileName}: не удалось разместить по общим координатам, вставлено по Origin.");
                            }
                        }
                        else
                        {
                            instance = RevitLinkInstance.Create(doc, loadResult.ElementId, ImportPlacement.Origin);
                        }

                        if (targetWsId != null)
                        {
                            Element? linkTypeElem = doc.GetElement(loadResult.ElementId);
                            if (linkTypeElem != null)
                                SetElementWorkset(linkTypeElem, targetWsId);
                            if (instance != null)
                                SetElementWorkset(instance, targetWsId);
                        }

                        addedCount++;
                    }
                    catch (Exception ex)
                    {
                        warnings.Add($"Ошибка загрузки {fileName}: {ex.Message}");
                    }
                }

                tx.Commit();
            }

            var report = new StringBuilder();
            report.AppendLine($"Добавлено: {addedCount}");
            report.AppendLine($"Обновлено: {updatedCount}");
            report.AppendLine($"Удалено: {deletedCount}");

            if (warnings.Count > 0)
            {
                report.AppendLine();
                report.AppendLine("Предупреждения:");
                foreach (string w in warnings)
                    report.AppendLine($"• {w}");
            }

            TaskDialog.Show("Синхронизация связей", report.ToString());
            return Result.Succeeded;
        }

        private static bool TryAcquireFromLink(Document doc, RevitLinkInstance donorInstance, out string error)
        {
            error = string.Empty;
            try
            {
                doc.AcquireCoordinates(donorInstance.Id);
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        private static string GetLinkFileName(RevitLinkType lt)
        {
            try
            {
                ExternalFileReference extRef = lt.GetExternalFileReference();
                if (extRef != null)
                {
                    ModelPath mp = extRef.GetAbsolutePath();
                    if (mp != null && !mp.Empty)
                    {
                        string visiblePath = ModelPathUtils.ConvertModelPathToUserVisiblePath(mp);
                        return ExtractFileName(visiblePath);
                    }
                }
            }
            catch { }

            return lt.Name;
        }

        private static string ExtractFileName(string path)
        {
            return Path.GetFileName(path.Replace('/', '\\'));
        }

        private static WorksetId GetOrCreateWorkset(Document doc, string worksetName)
        {
            Workset? existing = new FilteredWorksetCollector(doc)
                .OfKind(WorksetKind.UserWorkset)
                .FirstOrDefault(w => string.Equals(w.Name, worksetName, StringComparison.OrdinalIgnoreCase));

            if (existing != null)
                return existing.Id;

            Workset created = Workset.Create(doc, worksetName);
            return created.Id;
        }

        private static void AssignWorksetToLink(Document doc, RevitLinkType linkType, WorksetId worksetId)
        {
            SetElementWorkset(linkType, worksetId);

            var instances = new FilteredElementCollector(doc)
                .OfClass(typeof(RevitLinkInstance))
                .Cast<RevitLinkInstance>()
                .Where(i => i.GetTypeId() == linkType.Id);

            foreach (var inst in instances)
                SetElementWorkset(inst, worksetId);
        }

        private static void SetElementWorkset(Element elem, WorksetId worksetId)
        {
            Parameter? param = elem.get_Parameter(BuiltInParameter.ELEM_PARTITION_PARAM);
            if (param != null && !param.IsReadOnly)
                param.Set(worksetId.IntegerValue);
        }
    }
}
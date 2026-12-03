using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace LinkRegistrySync.Commands
{
    [Transaction(TransactionMode.Manual)]
    public class PublishCoordinatesCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            Document doc = commandData.Application.ActiveUIDocument.Document;

            // Берем все загруженные корневые связи и их первые экземпляры
            var instancesByType = new FilteredElementCollector(doc)
                .OfClass(typeof(RevitLinkInstance))
                .Cast<RevitLinkInstance>()
                .GroupBy(i => i.GetTypeId())
                .ToDictionary(g => g.Key, g => g.First());

            var loadedTypes = new FilteredElementCollector(doc)
                .OfClass(typeof(RevitLinkType))
                .Cast<RevitLinkType>()
                .Where(lt => !lt.IsNestedLink && lt.GetLinkedFileStatus() == LinkedFileStatus.Loaded)
                .ToList();

            if (loadedTypes.Count == 0)
            {
                TaskDialog.Show("Передача координат", "В модели нет загруженных корневых RVT-связей.");
                return Result.Succeeded;
            }

            var confirm = TaskDialog.Show(
                "Передача координат",
                $"Передать общие координаты из текущей модели в загруженные связи ({loadedTypes.Count} шт.) и сохранить их положения?",
                TaskDialogCommonButtons.Yes | TaskDialogCommonButtons.Cancel);

            if (confirm != TaskDialogResult.Yes)
                return Result.Cancelled;

            var publishedTypes = new List<RevitLinkType>();
            var errors = new List<string>();

            // Шаг 1. Передаем координаты в память связей (внутри транзакции)
            using (var tx = new Transaction(doc, "Передать координаты в связи"))
            {
                tx.Start();

                foreach (var lt in loadedTypes)
                {
                    if (!instancesByType.TryGetValue(lt.Id, out RevitLinkInstance? inst))
                    {
                        errors.Add($"{lt.Name}: не найден экземпляр связи в модели.");
                        continue;
                    }

                    try
                    {
                        doc.PublishCoordinates(new LinkElementId(inst.Id));
                        publishedTypes.Add(lt);
                    }
                    catch (Exception ex)
                    {
                        errors.Add($"{lt.Name} (Publish): {ex.Message}");
                    }
                }

                tx.Commit();
            }

            // Шаг 2. Сохраняем положения в файлы связей (строго ВНЕ транзакции)
            int savedCount = 0;
            var saveCallback = new AutoSaveCoordinatesCallback();

            foreach (var lt in publishedTypes)
            {
                try
                {
                    lt.SavePositions(saveCallback);
                    savedCount++;
                }
                catch (Exception ex)
                {
                    errors.Add($"{lt.Name} (SavePositions): {ex.Message}");
                }
            }

            var report = new StringBuilder();
            report.AppendLine($"Передано координат: {publishedTypes.Count} из {loadedTypes.Count}");
            report.AppendLine($"Сохранено в файлы связей: {savedCount}");

            if (errors.Count > 0)
            {
                report.AppendLine();
                report.AppendLine("Ошибки:");
                foreach (string err in errors)
                    report.AppendLine($"• {err}");
            }

            TaskDialog.Show("Передача координат", report.ToString());
            return Result.Succeeded;
        }
    }

    internal class AutoSaveCoordinatesCallback : ISaveSharedCoordinatesCallback
    {
        public SaveModifiedLinksOptions GetSaveModifiedLinksOption(RevitLinkType link)
        {
            return SaveModifiedLinksOptions.SaveLinks;
        }
    }
}
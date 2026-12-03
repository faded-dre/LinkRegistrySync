using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace LinkRegistrySync.Commands
{
    [Transaction(TransactionMode.Manual)]
    public class ReloadLoadedLinksCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
            => LinkReloadHelper.ExecuteReload(commandData.Application.ActiveUIDocument.Document, reloadAll: false);
    }

    [Transaction(TransactionMode.Manual)]
    public class ReloadAllLinksCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
            => LinkReloadHelper.ExecuteReload(commandData.Application.ActiveUIDocument.Document, reloadAll: true);
    }

    internal static class LinkReloadHelper
    {
        public static Result ExecuteReload(Document doc, bool reloadAll)
        {
            var allRootLinks = new FilteredElementCollector(doc)
                .OfClass(typeof(RevitLinkType))
                .Cast<RevitLinkType>()
                .Where(lt => !lt.IsNestedLink)
                .ToList();

            if (allRootLinks.Count == 0)
            {
                TaskDialog.Show("Обновление связей", "В проекте нет RVT-связей.");
                return Result.Succeeded;
            }

            var targetLinks = reloadAll
                ? allRootLinks
                : allRootLinks.Where(lt => lt.GetLinkedFileStatus() == LinkedFileStatus.Loaded).ToList();

            int skippedCount = allRootLinks.Count - targetLinks.Count;

            if (targetLinks.Count == 0)
            {
                TaskDialog.Show("Обновление связей", $"Нет загруженных связей для обновления (выгружено: {skippedCount}).");
                return Result.Succeeded;
            }

            int reloadedCount = 0;
            var errors = new List<string>();

            foreach (var linkType in targetLinks)
            {
                try
                {
                    LinkLoadResult loadResult = linkType.Reload();
                    if (loadResult.LoadResult == LinkLoadResultType.LinkLoaded)
                        reloadedCount++;
                    else
                        errors.Add($"{linkType.Name}: {loadResult.LoadResult}");
                }
                catch (Exception ex)
                {
                    errors.Add($"{linkType.Name}: {ex.Message}");
                }
            }

            string report = $"Обновлено связей: {reloadedCount} из {targetLinks.Count}";
            if (!reloadAll && skippedCount > 0)
                report += $"\nПропущено (выгружены): {skippedCount}";

            if (errors.Count > 0)
                report += "\n\nПроблемы:\n" + string.Join("\n", errors);

            TaskDialog.Show("Обновление связей", report);
            return Result.Succeeded;
        }
    }
}
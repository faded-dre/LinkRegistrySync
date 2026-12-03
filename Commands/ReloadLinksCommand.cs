using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace LinkRegistrySync.Commands
{
    [Transaction(TransactionMode.ReadOnly)]
    public class ReloadLoadedLinksCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            Document doc = commandData.Application.ActiveUIDocument.Document;

            var loadedLinks = new FilteredElementCollector(doc)
                .OfClass(typeof(RevitLinkType))
                .Cast<RevitLinkType>()
                .Where(lt => !lt.IsNestedLink && lt.GetLinkedFileStatus() == LinkedFileStatus.Loaded)
                .ToList();

            if (loadedLinks.Count == 0)
            {
                TaskDialog.Show("Обновление связей", "В проекте нет активных (загруженных) корневых RVT-связей.");
                return Result.Succeeded;
            }

            return ReloadHelper.ReloadLinks(loadedLinks, "Обновить загруженные связи");
        }
    }

    [Transaction(TransactionMode.ReadOnly)]
    public class ReloadAllLinksCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            Document doc = commandData.Application.ActiveUIDocument.Document;

            var allLinks = new FilteredElementCollector(doc)
                .OfClass(typeof(RevitLinkType))
                .Cast<RevitLinkType>()
                .Where(lt => !lt.IsNestedLink)
                .ToList();

            if (allLinks.Count == 0)
            {
                TaskDialog.Show("Обновление связей", "В проекте нет корневых RVT-связей.");
                return Result.Succeeded;
            }

            return ReloadHelper.ReloadLinks(allLinks, "Обновить все связи");
        }
    }

    [Transaction(TransactionMode.ReadOnly)]
    public class ReloadSelectedLinksCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            UIDocument uidoc = commandData.Application.ActiveUIDocument;
            Document doc = uidoc.Document;

            // 1. Проверяем, выделены ли связи на активном виде
            var selectedTypeIds = new HashSet<ElementId>();
            foreach (ElementId id in uidoc.Selection.GetElementIds())
            {
                if (doc.GetElement(id) is RevitLinkInstance inst)
                    selectedTypeIds.Add(inst.GetTypeId());
            }

            List<RevitLinkType> targets;
            if (selectedTypeIds.Count > 0)
            {
                targets = selectedTypeIds
                    .Select(id => doc.GetElement(id) as RevitLinkType)
                    .Where(lt => lt != null && !lt.IsNestedLink)
                    .Cast<RevitLinkType>()
                    .ToList();
            }
            else
            {
                // 2. Если на виде ничего не выделено — открываем окно выбора связей
                var allLinks = new FilteredElementCollector(doc)
                    .OfClass(typeof(RevitLinkType))
                    .Cast<RevitLinkType>()
                    .Where(lt => !lt.IsNestedLink)
                    .OrderBy(lt => lt.Name)
                    .ToList();

                if (allLinks.Count == 0)
                {
                    TaskDialog.Show("Обновление связей", "В проекте нет корневых RVT-связей.");
                    return Result.Succeeded;
                }

                targets = ShowPickerDialog(allLinks);
                if (targets.Count == 0)
                    return Result.Cancelled;
            }

            return ReloadHelper.ReloadLinks(targets, "Обновить выбранные связи");
        }

        private static List<RevitLinkType> ShowPickerDialog(List<RevitLinkType> allLinks)
        {
            var result = new List<RevitLinkType>();
            var checkBoxes = new List<(System.Windows.Controls.CheckBox Box, RevitLinkType Link)>();

            var win = new System.Windows.Window
            {
                Title = "Выберите связи для обновления",
                Width = 480,
                Height = 420,
                WindowStartupLocation = System.Windows.WindowStartupLocation.CenterScreen,
                Background = System.Windows.Media.Brushes.WhiteSmoke
            };

            var root = new System.Windows.Controls.DockPanel { Margin = new System.Windows.Thickness(12) };

            var btnPanel = new System.Windows.Controls.StackPanel
            {
                Orientation = System.Windows.Controls.Orientation.Horizontal,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
                Margin = new System.Windows.Thickness(0, 10, 0, 0)
            };

            var cancelBtn = new System.Windows.Controls.Button
            {
                Content = "Отмена",
                Width = 90,
                Height = 28,
                Margin = new System.Windows.Thickness(0, 0, 8, 0),
                IsCancel = true
            };

            var okBtn = new System.Windows.Controls.Button
            {
                Content = "Обновить",
                Width = 110,
                Height = 28,
                IsDefault = true
            };
            okBtn.Click += (_, _) => { win.DialogResult = true; win.Close(); };

            btnPanel.Children.Add(cancelBtn);
            btnPanel.Children.Add(okBtn);
            System.Windows.Controls.DockPanel.SetDock(btnPanel, System.Windows.Controls.Dock.Bottom);
            root.Children.Add(btnPanel);

            var listPanel = new System.Windows.Controls.StackPanel();
            foreach (var lt in allLinks)
            {
                var cb = new System.Windows.Controls.CheckBox
                {
                    Content = $"{lt.Name}  [{lt.GetLinkedFileStatus()}]",
                    Margin = new System.Windows.Thickness(4, 4, 4, 4)
                };
                checkBoxes.Add((cb, lt));
                listPanel.Children.Add(cb);
            }

            var scroll = new System.Windows.Controls.ScrollViewer
            {
                Content = listPanel,
                VerticalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Auto
            };
            root.Children.Add(scroll);
            win.Content = root;

            if (win.ShowDialog() == true)
            {
                result.AddRange(checkBoxes.Where(x => x.Box.IsChecked == true).Select(x => x.Link));
            }

            return result;
        }
    }

    internal static class ReloadHelper
    {
        public static Result ReloadLinks(List<RevitLinkType> targets, string title)
        {
            int reloaded = 0;
            var errors = new List<string>();

            foreach (var lt in targets)
            {
                try
                {
                    lt.Reload();
                    reloaded++;
                }
                catch (Exception ex)
                {
                    errors.Add($"{lt.Name}: {ex.Message}");
                }
            }

            string report = $"Обновлено связей: {reloaded} из {targets.Count}";
            if (errors.Count > 0)
                report += "\n\nОшибки:\n• " + string.Join("\n• ", errors);

            TaskDialog.Show(title, report);
            return Result.Succeeded;
        }
    }
}
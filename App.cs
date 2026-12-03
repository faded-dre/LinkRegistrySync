using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Autodesk.Revit.UI;

namespace LinkRegistrySync
{
    public class App : IExternalApplication
    {
        public Result OnStartup(UIControlledApplication application)
        {
            AppDomain.CurrentDomain.AssemblyResolve += (sender, args) =>
            {
                string assemblyName = new AssemblyName(args.Name).Name + ".dll";
                string libsFolder = Path.Combine(
                    Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location)!,
                    "Libs");
                string candidatePath = Path.Combine(libsFolder, assemblyName);

                return File.Exists(candidatePath) ? Assembly.LoadFrom(candidatePath) : null;
            };

            const string tabName = "BIM Tools";
            const string panelName = "Связи";

            try
            {
                application.CreateRibbonTab(tabName);
            }
            catch { }

            RibbonPanel panel = application.GetRibbonPanels(tabName)
                .FirstOrDefault(p => p.Name == panelName)
                ?? application.CreateRibbonPanel(tabName, panelName);

            string assemblyPath = Assembly.GetExecutingAssembly().Location;

            // 1. Синхронизация по Excel-реестру
            var syncBtnData = new PushButtonData(
                name: "SyncLinksBtn",
                text: "Синхронизация\nсвязей",
                assemblyName: assemblyPath,
                className: "LinkRegistrySync.Commands.SyncLinksCommand")
            {
                ToolTip = "Открывает менеджер связей: синхронизация по Excel-реестру, выбор связей и чистка лишних.",
                LargeImage = LoadIcon("sync_32.png")
            };
            panel.AddItem(syncBtnData);

            // 2. SplitButton: Обновление связей
            var reloadSplitData = new SplitButtonData("ReloadLinksSplit", "Обновить\nсвязи");
            SplitButton reloadSplit = (SplitButton)panel.AddItem(reloadSplitData);

            var reloadLoadedData = new PushButtonData(
                name: "ReloadLoadedBtn",
                text: "Обновить\nзагруженные",
                assemblyName: assemblyPath,
                className: "LinkRegistrySync.Commands.ReloadLoadedLinksCommand")
            {
                ToolTip = "Обновляет только активные (загруженные) связи. Выгруженные не трогает.",
                LargeImage = LoadIcon("reload_32.png")
            };

            var reloadSelectedData = new PushButtonData(
                name: "ReloadSelectedBtn",
                text: "Обновить\nвыбранные",
                assemblyName: assemblyPath,
                className: "LinkRegistrySync.Commands.ReloadSelectedLinksCommand")
            {
                ToolTip = "Обновляет связи, выделенные на виде, или открывает список для выбора.",
                LargeImage = LoadIcon("reload_32.png")
            };

            var reloadAllData = new PushButtonData(
                name: "ReloadAllBtn",
                text: "Обновить\nвсе связи",
                assemblyName: assemblyPath,
                className: "LinkRegistrySync.Commands.ReloadAllLinksCommand")
            {
                ToolTip = "Принудительно обновляет и подгружает все корневые связи в проекте, включая выгруженные.",
                LargeImage = LoadIcon("reload_32.png")
            };
            var publishCoordsBtn = new PushButtonData(
                name: "PublishCoordsBtn",
                text: "Передать\nкоординаты",
                assemblyName: assemblyPath,
                className: "LinkRegistrySync.Commands.PublishCoordinatesCommand")
            {
                ToolTip = "Передает общие координаты из текущей модели во все загруженные корневые связи и сохраняет их положения.",
                LargeImage = LoadIcon("coords_32.png")
            };
            panel.AddItem(publishCoordsBtn);

            reloadSplit.AddPushButton(reloadLoadedData);
            reloadSplit.AddPushButton(reloadSelectedData);
            reloadSplit.AddPushButton(reloadAllData);
            reloadSplit.IsSynchronizedWithCurrentItem = false;

            // 3. SplitButton: Выгрузка реестра и батч-скрипта
            var exportSplitData = new SplitButtonData("ExportLinksSplit", "Выгрузить");
            SplitButton exportSplit = (SplitButton)panel.AddItem(exportSplitData);

            var exportExcelData = new PushButtonData(
                name: "ExportExcelBtn",
                text: "Выгрузить\nв Excel",
                assemblyName: assemblyPath,
                className: "LinkRegistrySync.Commands.ExportExcelLinksCommand")
            {
                ToolTip = "Сохраняет реестр текущих связей в .xlsx по встроенному шаблону.",
                LargeImage = LoadIcon("export_32.png")
            };

            var exportBatchData = new PushButtonData(
                name: "ExportBatchBtn",
                text: "Выгрузить\n.bat файл",
                assemblyName: assemblyPath,
                className: "LinkRegistrySync.Commands.ExportBatchLinksCommand")
            {
                ToolTip = "Создает .bat скрипт для запуска на сервере с пересчетом путей под Navisworks.",
                LargeImage = LoadIcon("export_32.png")
            };

            exportSplit.AddPushButton(exportExcelData);
            exportSplit.AddPushButton(exportBatchData);
            exportSplit.IsSynchronizedWithCurrentItem = false;

            // 4. Конструктор реестра связей
            var builderBtnData = new PushButtonData(
                name: "BuildRegistryBtn",
                text: "Конструктор\nреестра",
                assemblyName: assemblyPath,
                className: "LinkRegistrySync.Commands.BuildRegistryCommand")
            {
                ToolTip = "Позволяет собрать новый Excel-реестр связей из выбранных .rvt файлов.",
                LargeImage = LoadIcon("builder_32.png")
            };
            panel.AddItem(builderBtnData);

            return Result.Succeeded;
        }

        public Result OnShutdown(UIControlledApplication application) => Result.Succeeded;

        private static ImageSource? LoadIcon(string fileName)
        {
            try
            {
                Assembly asm = Assembly.GetExecutingAssembly();
                string? resourceName = asm.GetManifestResourceNames()
                    .FirstOrDefault(n => n.EndsWith(fileName, StringComparison.OrdinalIgnoreCase));

                if (resourceName == null)
                    return null;

                using Stream? stream = asm.GetManifestResourceStream(resourceName);
                if (stream == null)
                    return null;

                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.StreamSource = stream;
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.EndInit();
                bmp.Freeze();
                return bmp;
            }
            catch
            {
                return null;
            }
        }
    }
}
using System;
using System.IO;
using System.Linq;
using System.Reflection;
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
                ToolTip = "Загружает актуальные связи по Excel-реестру, удаляет лишние и распределяет по рабочим наборам."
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
                ToolTip = "Обновляет только активные (загруженные) связи. Выгруженные не трогает."
            };

            var reloadAllData = new PushButtonData(
                name: "ReloadAllBtn",
                text: "Обновить\nвсе связи",
                assemblyName: assemblyPath,
                className: "LinkRegistrySync.Commands.ReloadAllLinksCommand")
            {
                ToolTip = "Принудительно обновляет и подгружает все корневые связи в проекте, включая выгруженные."
            };

            reloadSplit.AddPushButton(reloadLoadedData);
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
                ToolTip = "Сохраняет реестр текущих связей в .xlsx по встроенному шаблону."
            };

            var exportBatchData = new PushButtonData(
                name: "ExportBatchBtn",
                text: "Выгрузить\n.bat файл",
                assemblyName: assemblyPath,
                className: "LinkRegistrySync.Commands.ExportBatchLinksCommand")
            {
                ToolTip = "Создает .bat скрипт для запуска на сервере с пересчетом путей под Navisworks."
            };

            exportSplit.AddPushButton(exportExcelData);
            exportSplit.AddPushButton(exportBatchData);
            exportSplit.IsSynchronizedWithCurrentItem = false;

            return Result.Succeeded;
        }

        public Result OnShutdown(UIControlledApplication application) => Result.Succeeded;
    }
}
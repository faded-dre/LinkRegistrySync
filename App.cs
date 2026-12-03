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

            var syncBtnData = new PushButtonData(
                name: "SyncLinksBtn",
                text: "Синхронизация\nсвязей",
                assemblyName: assemblyPath,
                className: "LinkRegistrySync.Commands.SyncLinksCommand")
            {
                ToolTip = "Загружает актуальные связи по Excel-реестру, удаляет лишние и распределяет по рабочим наборам."
            };
            panel.AddItem(syncBtnData);

            var splitBtnData = new SplitButtonData("ReloadLinksSplit", "Обновить\nсвязи");
            SplitButton splitBtn = (SplitButton)panel.AddItem(splitBtnData);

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

            splitBtn.AddPushButton(reloadLoadedData);
            splitBtn.AddPushButton(reloadAllData);
            splitBtn.IsSynchronizedWithCurrentItem = false;

            var exportBtnData = new PushButtonData(
                name: "ExportLinksBtn",
                text: "Выгрузить\nреестр",
                assemblyName: assemblyPath,
                className: "LinkRegistrySync.Commands.ExportLinksCommand")
            {
                ToolTip = "Экспортирует текущие связи модели в шаблонный .xlsx и при необходимости формирует .bat для Navisworks."
            };
            panel.AddItem(exportBtnData);

            return Result.Succeeded;
        }

        public Result OnShutdown(UIControlledApplication application) => Result.Succeeded;
    }
}
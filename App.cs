using System.Reflection;
using Autodesk.Revit.UI;

namespace LinkRegistrySync
{
    public class App : IExternalApplication
    {
        public Result OnStartup(UIControlledApplication application)
        {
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

            // Кнопка 1: Синхронизация по реестру
            var syncBtnData = new PushButtonData(
                name: "SyncLinksBtn",
                text: "Синхронизация\nсвязей",
                assemblyName: assemblyPath,
                className: "LinkRegistrySync.Commands.SyncLinksCommand")
            {
                ToolTip = "Загружает актуальные связи по Excel-реестру, удаляет лишние и распределяет по рабочим наборам."
            };
            panel.AddItem(syncBtnData);

            // Кнопка 2 (SplitButton): Обновление связей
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
            splitBtn.IsSynchronizedWithCurrentItem = false; // Чтобы верхней всегда оставалась "Обновить загруженные"

            return Result.Succeeded;
        }

        public Result OnShutdown(UIControlledApplication application) => Result.Succeeded;
    }
}
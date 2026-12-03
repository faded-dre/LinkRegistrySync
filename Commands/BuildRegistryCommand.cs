using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using LinkRegistrySync.Views;

namespace LinkRegistrySync.Commands
{
    [Transaction(TransactionMode.ReadOnly)]
    public class BuildRegistryCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            var win = new RegistryBuilderWindow();
            win.ShowDialog();
            return Result.Succeeded;
        }
    }
}
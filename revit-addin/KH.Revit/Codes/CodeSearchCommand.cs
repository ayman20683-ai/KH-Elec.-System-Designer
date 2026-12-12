using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace KH.Revit.Codes
{
    /// <summary>Opens KH Code Search (search the user's own copy of the NEC / other codes, with pages). Read-only.</summary>
    [Transaction(TransactionMode.ReadOnly)]
    public sealed class CodeSearchCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            CodeSearchWindow.ShowSingle(data.Application.MainWindowHandle);
            return Result.Succeeded;
        }
    }
}

using ModelingToolkit.Core.Editing;
using ModelingToolkit.Gui.ViewModels;

namespace ModelingToolkit.Gui.Tests;

/// <summary>What the panels edit with in the tests: a session, the messages told, and a selection in its model.</summary>
internal sealed class SessionEditing(EditSession session) : IDocumentEditing, IDisposable
{
    public EntitySelection Selection { get; } = new(session.Document);

    EntitySelection? IDocumentEditing.Selection => Selection;

    public List<string> Reports { get; } = [];

    public bool Edit(IEditCommand command)
    {
        try
        {
            session.Execute(command);
            return true;
        }
        catch (EditRefusedException exception)
        {
            Reports.Add(exception.Message);
            return false;
        }
    }

    public void Report(string message) => Reports.Add(message);

    public void Dispose() => Selection.Dispose();
}

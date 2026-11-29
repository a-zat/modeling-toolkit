using ModelingToolkit.Core.Editing;

namespace ModelingToolkit.Gui.ViewModels;

/// <summary>
/// How the panels of a workspace, the outline, the layers and the properties, change its document: the commands run
/// where it is edited, what is told to the user, and the entities selected. A panel without it only shows.
/// </summary>
public interface IDocumentEditing
{
    /// <summary>Runs a command; false when it was refused, which is told, or nothing can be edited now.</summary>
    bool Edit(IEditCommand command);

    /// <summary>Tells the user something, such as why an edit was refused, in the status bar.</summary>
    void Report(string message);

    /// <summary>The entities selected in the workspace, which the panels show and change; null without a document.</summary>
    EntitySelection? Selection { get; }
}

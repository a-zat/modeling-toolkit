using CommunityToolkit.Mvvm.ComponentModel;
using ModelingToolkit.Core.Editing.Tools;

namespace ModelingToolkit.Gui.ViewModels;

/// <summary>A kind of point or direction the pointer snaps to, which the settings turn on or off.</summary>
public sealed partial class SnapOptionViewModel(SnapKinds kind, string name, string description) : ObservableObject
{
    public SnapKinds Kind { get; } = kind;

    public string Name { get; } = name;

    public string Description { get; } = description;

    [ObservableProperty]
    public partial bool IsOn { get; set; } = true;
}

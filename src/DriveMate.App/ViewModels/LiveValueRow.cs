using CommunityToolkit.Mvvm.ComponentModel;
using DriveMate.Contracts;

namespace DriveMate.App.ViewModels;

/// <summary>One read-only value on screen, such as the motor's actual speed.</summary>
public sealed partial class LiveValueRow(ParameterDefinition definition) : ObservableObject
{
    [ObservableProperty]
    private string _valueText = "-";

    public ParameterDefinition Definition { get; } = definition;

    public string Name => Definition.Name;

    public string Unit => Definition.Unit;

    public string Description => Definition.Description;
}

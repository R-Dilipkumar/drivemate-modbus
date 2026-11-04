namespace DriveMate.App.ViewModels;

/// <summary>Pop-up windows, kept behind an interface so the view model holds no window code.</summary>
public interface IUserDialogs
{
    string? PickSetupFileToSave(string suggestedName);

    string? PickSetupFileToOpen();

    bool Confirm(string title, string message);
}

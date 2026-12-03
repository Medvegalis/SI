namespace SImulator.ViewModel.Contracts;

public interface ICommandExecutor
{
    void OnStage(string stageName);

    void AskStake(string connectionId, int maximum);

    void AskTextAnswer();

    void AskOralAnswer(string connectionId);

    void Cancel();

<<<<<<< Updated upstream
    void AskPressButton();
=======
    /// <summary>
    /// Notifies the command executor whether player buttons may currently accept presses.
    /// </summary>
    /// <param name="canPress">Whether buttons are armed.</param>
    void SetButtonsEnabled(bool canPress) { }
>>>>>>> Stashed changes
}

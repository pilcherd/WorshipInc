namespace Worship;

// Only the operator scene controls the app-wide iPad idle timer.
internal sealed class TabletAwake(Action<bool> setIdleTimerDisabled)
{
    private bool active, enabled, applied;

    public void SetActive(bool value)
    {
        active = value;
        Update();
    }

    public void SetEnabled(bool value)
    {
        enabled = value;
        Update();
    }

    private void Update()
    {
        bool required = active && enabled;
        if (required == applied)
        {
            return;
        }

        setIdleTimerDisabled(required);
        applied = required;
    }
}

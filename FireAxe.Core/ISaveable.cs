using System;
using System.Threading;
using System.Threading.Tasks;

namespace FireAxe;

public interface ISaveable
{
    bool CanSave => true;

    bool RequestSave { get; set; }

    void Save();

    Func<CancellationToken, Task>? CaptureAsyncSaveAction() => null;

    async Task<bool> SaveBeforeLeavingAsync(Func<Exception, Task<SaveFailureChoice>> onError)
    {
        while (CanSave)
        {
            try
            {
                Save();
                RequestSave = false;
                return true;
            }
            catch (Exception ex)
            {
                RequestSave = true;
                Serilog.Log.Error(ex, "Failed to save {Saveable} before leaving.", GetType().Name);
                switch (await onError(ex))
                {
                    case SaveFailureChoice.Retry:
                        continue;
                    case SaveFailureChoice.Discard:
                        return true;
                    default:
                        return false;
                }
            }
        }
        // An unreadable settings file is protected for the whole session.
        return true;
    }
}

public enum SaveFailureChoice
{
    Cancel,
    Retry,
    Discard
}

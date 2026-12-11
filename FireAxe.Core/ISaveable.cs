using System;
using System.Threading;
using System.Threading.Tasks;

namespace FireAxe;

public interface ISaveable
{
    bool RequestSave { get; set; }

    void Save();

    Func<CancellationToken, Task>? CaptureAsyncSaveAction() => null;
}

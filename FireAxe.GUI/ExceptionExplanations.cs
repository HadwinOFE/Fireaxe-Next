using FireAxe.Resources;
using System;
using System.IO;
using System.Net.Http;

namespace FireAxe;

public static class ExceptionExplanations
{
    internal static string Summary(Exception exception)
    {
        string message = exception.Message.ReplaceLineEndings(" ").Trim();
        return message.Length > 240 ? message[..240] + "…" : message;
    }

    public static void Register(ObjectExplanationManager manager)
    {
        ArgumentNullException.ThrowIfNull(manager);

        // The manager walks up from the runtime type. This is the final fallback.
        manager.Register<Exception>((exception, arg) =>
        {
            if (arg is ExceptionExplanationScene scene)
            {
                if (scene == ExceptionExplanationScene.Notice) return Summary(exception);
                if (scene == ExceptionExplanationScene.Input)
                {
                    return $"{Texts.InvalidInputMessage} ({exception.GetType().Name})";
                }
            }
            return Texts.ExceptionOccurMessage + '\n' + exception.ToString();
        });
        manager.Register<ArgumentException>((exception, arg) =>
        {
            if (arg is ExceptionExplanationScene scene)
            {
                if (scene == ExceptionExplanationScene.Input)
                {
                    return exception.Message;
                }
            }
            return null;
        });
        manager.Register<ArgumentOutOfRangeException>((exception, arg) =>
        {
            if (arg is ExceptionExplanationScene scene)
            {
                if (scene == ExceptionExplanationScene.Input)
                {
                    return Texts.ValueMustBeWithinValidRange;
                }
            }
            return null;
        });
        manager.Register<FileNameExistsException>((exception, arg) => Texts.FileNameExists);
        manager.Register<InvalidFilePathException>((exception, arg) => Texts.InvalidFilePath);
        manager.Register<AddonNameExistsException>((exception, arg) => Texts.ItemNameExists);
        manager.Register<AddonNodeInvalidMoveException>((exception, arg) => Texts.AddonNodeInvalidMoveMessage);
        manager.Register<AddonNodeMoveDeniedException>((exception, arg) => Texts.AddonMoveDeniedMessage.FormatNoThrow(exception.AddonNode.NodePath));
        manager.Register<FileOutOfAddonRootException>((exception, arg) => Texts.FileMustBeInCurrentDirectory);
        manager.Register<SaveBackupException>((exception, arg) =>
            Texts.SaveBackupFailed.FormatNoThrow(exception.DirectoryPath));
        manager.Register<AddonListCorruptedException>((exception, arg) =>
            exception.BackupPath is null ? Texts.AddonListBackupFailed.FormatNoThrow(exception.AddonListPath)
                : Texts.AddonListCorruptedMessage.FormatNoThrow(exception.AddonListPath, exception.BackupPath));
        manager.Register<PushRecoveryException>((exception, _) => Texts.PushRecoveryPaused.FormatNoThrow(exception.Journal));
        manager.Register<PushPermissionException>((exception, arg) => manager.Get(exception.InnerException!, arg));
        manager.Register<PushRollbackException>((exception, arg) =>
            (exception.Restored ? Texts.PushRolledBack : Texts.PushRollbackIncomplete) + "\n\n"
                + manager.Get(exception.InnerException!, arg));
        manager.Register<UnauthorizedAccessException>((exception, arg) =>
            Explain(exception, arg, Texts.UnauthorizedAccessExceptionMessage));
        manager.Register<HttpRequestException>((exception, arg) =>
            Explain(exception, arg, Texts.NetworkRequestExceptionMessage));
        manager.Register<IOException>((exception, arg) => (exception.HResult & 0xFFFF) switch
        {
            1314 => Explain(exception, arg, Texts.SymlinkPrivilegeExceptionMessage),
            32 or 33 => Explain(exception, arg, Texts.FileInUseExceptionMessage),
            _ => arg is ExceptionExplanationScene.Notice ? Texts.FileIOExceptionMessage : null
        });

        static string? Explain(Exception exception, object? arg, string message) => arg switch
        {
            ExceptionExplanationScene.Input => null,
            ExceptionExplanationScene.Notice => message,
            _ => $"{message}\n\n{exception.Message}"
        };
    }
}

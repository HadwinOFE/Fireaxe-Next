using FireAxe.Resources;
using System;
using System.IO;
using System.Net.Http;

namespace FireAxe;

public static class ExceptionExplanations
{
    public static void Register(ObjectExplanationManager manager)
    {
        ArgumentNullException.ThrowIfNull(manager);

        manager.Register<Exception>((exception, arg) =>
        {
            if (arg is ExceptionExplanationScene scene)
            {
                if (scene == ExceptionExplanationScene.Notice) return exception.Message;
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
        manager.Register<PushPermissionException>((exception, arg) => manager.Get(exception.InnerException!));
        manager.Register<PushRollbackException>((exception, arg) =>
            (exception.Restored ? Texts.PushRolledBack : Texts.PushRollbackIncomplete) + "\n\n"
                + manager.Get(exception.InnerException!));
        manager.Register<UnauthorizedAccessException>((exception, arg) =>
        {
            if (arg is ExceptionExplanationScene.Input)
            {
                return null;
            }
            return $"{Texts.UnauthorizedAccessExceptionMessage}\n\n{exception.Message}";
        });
        manager.Register<IOException>((exception, arg) =>
        {
            if (arg is ExceptionExplanationScene.Input)
            {
                return null;
            }
            int win32Error = exception.HResult & 0xFFFF;
            if (win32Error == 1314)
            {
                return $"{Texts.SymlinkPrivilegeExceptionMessage}\n\n{exception.Message}";
            }
            if (win32Error is 32 or 33)
            {
                return $"{Texts.FileInUseExceptionMessage}\n\n{exception.Message}";
            }
            return null;
        });
        manager.Register<HttpRequestException>((exception, arg) =>
        {
            if (arg is ExceptionExplanationScene.Input)
            {
                return null;
            }
            return $"{Texts.NetworkRequestExceptionMessage}\n\n{exception.Message}";
        });
    }
}

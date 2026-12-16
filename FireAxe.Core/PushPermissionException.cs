namespace FireAxe;

// Only raised before staging. A later failure must retain the rollback status.
public sealed class PushPermissionException(Exception cause)
    : IOException("Unable to create symbolic links in the game directory.", cause);

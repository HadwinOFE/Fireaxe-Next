using System;

namespace FireAxe.ViewModels;

// Reply to the workshop update summary prompt (#52). Later is the default
// value on purpose: Esc and closing the dialog both yield it, so
// dismissing the prompt never downloads or ignores anything.
public enum WorkshopUpdatePromptReply
{
    Later,
    UpdateAll,
    IgnoreThisVersion
}

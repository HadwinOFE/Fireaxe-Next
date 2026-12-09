using System;
using Avalonia.Data.Converters;
using FireAxe.Resources;

namespace FireAxe.ValueConverters;

public static class StringConverters
{
    public static IValueConverter ShowEmpty { get; } = new FuncValueConverter<string?, string>(value =>
    {
        if (string.IsNullOrEmpty(value))
        {
            return Texts.Empty;
        }
        return value;
    });

    // Last path segment, for showing a conflicting file's name before its full path.
    public static IValueConverter FileName { get; } = new FuncValueConverter<string?, string>(value =>
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }
        int separatorIndex = value.LastIndexOfAny(['/', '\\']);
        return separatorIndex >= 0 ? value[(separatorIndex + 1)..] : value;
    });
}
using FireAxe.Resources;

namespace FireAxe
{
    internal static class ProductionText
    {
        internal static string FormatNoThrow(this string? format, params object?[] args)
        {
            try { return string.Format(format ?? "", args); }
            catch (FormatException) { return format ?? ""; }
        }

        internal static string Bytes(double value)
        {
            string[] units = ["B", "KiB", "MiB", "GiB", "TiB"];
            int index = 0;
            while (value >= 1000 && index < units.Length - 1)
            {
                index++;
                value /= 1024;
            }
            return value.ToString("F1") + units[index];
        }

        internal static ObjectExplanationManager Explanations { get; } = Register();

        private static ObjectExplanationManager Register()
        {
            var manager = ObjectExplanationManager.Default;
            ExceptionExplanations.Register(manager);
            AddonProblemExplanations.Register(manager);
            return manager;
        }
    }
}

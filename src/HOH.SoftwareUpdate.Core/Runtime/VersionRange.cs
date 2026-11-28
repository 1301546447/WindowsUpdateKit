using System;

namespace HOH.SoftwareUpdate.Core.Runtime
{
    public static class VersionRange
    {
        public static bool IsWithin(string actual, string minimum, string maximum)
        {
            if (string.IsNullOrWhiteSpace(minimum) && string.IsNullOrWhiteSpace(maximum))
                return true;
            Version actualVersion;
            if (!Version.TryParse(Normalize(actual), out actualVersion)) return false;
            if (!string.IsNullOrWhiteSpace(minimum))
            {
                Version min;
                if (!Version.TryParse(Normalize(minimum), out min)) return false;
                if (actualVersion < min) return false;
            }
            if (!string.IsNullOrWhiteSpace(maximum))
            {
                Version max;
                if (!Version.TryParse(Normalize(maximum), out max)) return false;
                if (actualVersion > max) return false;
            }
            return true;
        }

        private static string Normalize(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return text;
            var value = text.Trim();
            var space = value.IndexOf(' ');
            return space > 0 ? value.Substring(0, space) : value;
        }
    }
}
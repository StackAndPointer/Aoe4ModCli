using System;
using System.Linq;
using System.Text.RegularExpressions;

namespace Aoe4ModCli
{
    internal static class AttributePath
    {
        internal static string CanonicalInstance(string text)
        {
            string path = text.Replace('/', '\\');
            var parts = path.Split('\\');
            if (parts.Length < 2 || parts.Any(p => !Regex.IsMatch(p, @"\A[a-zA-Z0-9][a-zA-Z0-9_-]*\z") ||
                Regex.IsMatch(p, @"\A(CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9])\z", RegexOptions.IgnoreCase)))
                throw new ArgumentException("Expected a template-qualified instance path: " + text);
            return path;
        }
    }
}

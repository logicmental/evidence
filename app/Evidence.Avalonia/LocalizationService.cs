using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Resources;

namespace Evidence;

internal sealed class LocalizationService
{
    private static readonly ResourceManager Resources =
        new("Evidence.Resources.Strings", typeof(LocalizationService).Assembly);

    private readonly CultureInfo _culture;

    public LocalizationService(string language)
    {
        _culture = CreateCulture(language);
    }

        public string GetString(string key) => Resources.GetString(key, _culture) ?? key;

        public static IReadOnlyList<string> AvailableLanguageCodes()
    {
        var codes = new List<string> { "en" };
        try
        {
            var assemblyName = typeof(LocalizationService).Assembly.GetName().Name + ".resources.dll";
            foreach (var directory in Directory.EnumerateDirectories(AppContext.BaseDirectory))
            {
                var code = Path.GetFileName(directory);
                if (code.Length is 2 or 5 && File.Exists(Path.Combine(directory, assemblyName)))
                    codes.Add(code);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
        return codes.Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(code => code, StringComparer.OrdinalIgnoreCase).ToArray();
    }

        public static string LocaleFor(string language)
    {
        if (string.IsNullOrWhiteSpace(language))
            return "en-US";
        try
        {
            
            return CultureInfo.CreateSpecificCulture(language).Name;
        }
        catch (CultureNotFoundException)
        {
            return "en-US";
        }
    }

    private static CultureInfo CreateCulture(string language)
    {
        if (string.IsNullOrWhiteSpace(language) ||
            language.Equals("en", StringComparison.OrdinalIgnoreCase))
            return CultureInfo.InvariantCulture;
        try
        {
            return CultureInfo.GetCultureInfo(language);
        }
        catch (CultureNotFoundException)
        {
            return CultureInfo.InvariantCulture;
        }
    }
}

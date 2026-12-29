using System;
using System.Collections;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Reflection;

namespace Aoe4ModCli
{
    internal static class PackMetadata
    {
        internal static void Create(EditorHost host, object mod, string assets, string locdbPath, string name,
            string displayName, string description, string localeName)
        {
            var culture = CultureInfo.GetCultureInfo(localeName);
            if (string.IsNullOrEmpty(culture.Name) || culture.IsNeutralCulture)
                throw new ArgumentException("Specify a locale with a region, such as en-US or zh-CN.");
            var localization = host.Load("Essence.Editor.Localization.Core.dll");
            Type loc(string type) => localization.GetType("Essence.Editor.Localization." + type, true);
            var metadata = Activator.CreateInstance(loc("Metadata"));
            var locale = Activator.CreateInstance(loc("Locale"), culture.Name);
            locale.GetType().GetProperty("DisplayName").SetValue(locale, culture.DisplayName);
            ((IList)metadata.GetType().GetProperty("Locales").GetValue(metadata)).Add(locale);
            var storage = Activator.CreateInstance(loc("StorageLocation"));
            storage.GetType().GetProperty("DisplayName").SetValue(storage, "Default");
            ((IList)metadata.GetType().GetProperty("StorageLocations").GetValue(metadata)).Add(storage);
            var db = Activator.CreateInstance(loc("LocDB"), metadata, host.Export(loc("ILocStringIDGenerator")));
            var escape = host.Load("Essence.Core.dll").GetType("Essence.Core.IO.UCS", true).GetMethod("Escape", new[] { typeof(string) });
            int text(string value, string note)
            {
                if (string.IsNullOrEmpty(value)) return 0;
                var entry = db.GetType().GetMethod("NewLocString", Type.EmptyTypes).Invoke(db, null);
                entry.GetType().GetProperty("Notes").SetValue(entry, note);
                entry.GetType().GetProperty("Text").SetValue(entry, escape.Invoke(null, new object[] { value }));
                ((IList)db.GetType().GetProperty("LocStrings").GetValue(db)).Add(entry);
                return (int)entry.GetType().GetProperty("ID").GetValue(entry);
            }
            int title = text(displayName ?? name, "Mod name.");
            int detail = text(description, "Mod description.");
            Directory.CreateDirectory(Path.GetDirectoryName(locdbPath));
            metadata.GetType().GetMethod("Save", new[] { typeof(string) }).Invoke(metadata, new object[] { locdbPath });
            db.GetType().GetMethod("Save", new[] { typeof(string) }).Invoke(db, new object[] { locdbPath });

            var service = host.Core.GetType("Essence.Editor.Core.Services.IReflectService", true);
            var reflect = host.Export(service);
            string file = Path.Combine(assets, "mod" + service.GetProperty("DefaultExtension").GetValue(reflect));
            var record = service.GetMethod("NewObject", new[] { typeof(string), typeof(string), typeof(string) })
                .Invoke(reflect, new object[] { file, "Mod", name });
            if (record == null) throw new InvalidDataException("Official reflect service could not create mod metadata.");
            var bind = host.Modding.GetType("Essence.Editor.Modding.ModEditor", true)
                .GetMethod("SetReflectLocString", BindingFlags.NonPublic | BindingFlags.Static);
            SetLocString(bind, mod, record, "m_name", title);
            if (detail != 0) SetLocString(bind, mod, record, "m_description", detail);
            if (!(bool)service.GetMethod("Save", new[] { typeof(string) }).Invoke(reflect, new object[] { file }))
                throw new IOException("Official reflect service could not save mod metadata: " + file);
        }

        private static void SetLocString(MethodInfo bind, object mod, object metadata, string field, int id)
        {
            var value = TypeDescriptor.GetProperties(metadata)[field]?.GetValue(metadata) ??
                throw new InvalidDataException("Missing official metadata field: " + field);
            bind.Invoke(null, new[] { mod, value, id });
        }
    }
}

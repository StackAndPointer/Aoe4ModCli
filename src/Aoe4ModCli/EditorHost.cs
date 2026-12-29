using System;
using System.ComponentModel.Composition;
using System.ComponentModel.Composition.Hosting;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Windows;
using System.Windows.Media;

namespace Aoe4ModCli
{
    internal sealed class EditorHost : IDisposable
    {
        internal static readonly string Game = AppDomain.CurrentDomain.BaseDirectory;
        internal Assembly Attributes { get; private set; }
        internal Assembly Modding { get; private set; }
        internal Assembly Core { get; private set; }
        internal Type Factory { get; private set; }
        private readonly string oldDirectory = Directory.GetCurrentDirectory();
        private Type bridge;
        private object instance;
        private bool initialized;

        internal void CheckNoWindow()
        {
            if (Application.Current?.Windows.Count > 0)
                throw new InvalidOperationException("The installed editor API created a WPF window.");
        }

        internal EditorHost()
        {
            foreach (string file in new[] { "EssenceEditor.exe", "Essence.Editor.Core.dll", "Essence.Editor.Bridge.dll",
                "Essence.Editor.Attributes.dll", "Essence.Editor.Modding.dll", "Essence.Editor.Localization.dll",
                "Essence.Editor.Localization.Core.dll" })
                if (!File.Exists(Path.Combine(Game, file)))
                    throw new InvalidOperationException($"Place the CLI in the Content Editor installation directory. Missing {file} in {Game}");
            Directory.SetCurrentDirectory(Game);
            AppDomain.CurrentDomain.AssemblyResolve += Resolve;
        }

        internal Assembly Load(string name) => Assembly.LoadFrom(Path.Combine(Game, name));

        internal object Export(Type contract) => Factory.GetMethods().Single(m =>
            m.Name == "GetExportedValue" && m.IsGenericMethodDefinition &&
            m.GetGenericArguments().Length == 1 && m.GetParameters().Length == 0)
            .MakeGenericMethod(contract).Invoke(null, null);

        private Assembly Resolve(object sender, ResolveEventArgs args)
        {
            string path = Path.Combine(Game, new AssemblyName(args.Name).Name + ".dll");
            return File.Exists(path) ? Assembly.LoadFrom(path) : null;
        }

        internal void Start()
        {
            // Same RTM composition and no-render bridge startup as AoE4MapCLI.
            Program.Stage("load assemblies");
            Assembly editor = Load("EssenceEditor.exe");
            Core = Load("Essence.Editor.Core.dll");
            bridge = Load("Essence.Editor.Bridge.dll").GetType("Essence.Editor.Bridge.Bridge", true);
            bridge.GetMethod("Configure").Invoke(null, null);
            Type appType = Core.GetType("Essence.Editor.Core.App", true);
            object app = Activator.CreateInstance(appType, new object[] { null });
            Program.Stage("compose editor services");
            Factory = Core.GetType("Essence.Editor.Core.GlobalFactory", true);
            var catalog = activeCatalog = (AggregateCatalog)Factory.GetMethod("CreateDefaultCatalog").Invoke(null, null);
            foreach (var existing in catalog.Catalogs.OfType<AssemblyCatalog>().Where(c => c.Assembly == editor).ToArray())
                catalog.Catalogs.Remove(existing);
            var config = HostConfiguration.Bind(Core.GetType("Essence.Editor.Core.IConfiguration", true));
            catalog.Catalogs.Add(new TypeCatalog(editor.GetTypes()
                .Where(t => t.FullName != "Essence.Editor.Configuration").Concat(new[] { config })));

            // Load these after creating the default catalog so their exports are not registered twice.
            Attributes = Load("Essence.Editor.Attributes.dll");
            var localization = Load("Essence.Editor.Localization.dll");
            var localizationCore = Load("Essence.Editor.Localization.Core.dll");
            Modding = Load("Essence.Editor.Modding.dll");
            foreach (var assembly in new[] { Attributes, localization, localizationCore, Modding })
                if (!catalog.Catalogs.OfType<AssemblyCatalog>().Any(c => c.Assembly == assembly))
                    catalog.Catalogs.Add(new AssemblyCatalog(assembly));
            var compose = Factory.GetMethods().Single(m => m.Name == "Compose" && m.GetParameters().Length == 4);
            var flags = Enum.Parse(Core.GetType("Essence.Editor.Core.ConfigurationFlags", true), "RTM");
            compose.Invoke(null, new[] { catalog, flags, null, app });
            Program.Stage("initialize native bridge");
            bridge.GetMethod("Initialize").Invoke(null, new object[] { true });
            initialized = true;
            instance = bridge.GetProperty("Instance").GetValue(null);
            object[] args = { "" };
            if (!(bool)bridge.GetMethod("LoadAll").Invoke(instance, args))
                throw new InvalidOperationException("Bridge.LoadAll failed at " + args[0]);
            Program.Stage("initialize development environment");
            object environment = appType.GetProperty("DevelopmentEnvironment",
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance).GetValue(app);
            if (!(bool)Core.GetType("Essence.Editor.Core.IDevelopmentEnvironment", true)
                .GetMethod("Initialize").Invoke(environment, null))
                throw new InvalidOperationException("Development environment initialization failed.");
        }

        private AggregateCatalog activeCatalog;

        public void Dispose()
        {
            try
            {
                if (initialized)
                {
                    try { if (instance != null) bridge.GetMethod("Unload").Invoke(instance, null); }
                    finally { bridge.GetMethod("Shutdown").Invoke(null, null); }
                }
            }
            finally
            {
                activeCatalog?.Dispose();
                AppDomain.CurrentDomain.AssemblyResolve -= Resolve;
                Directory.SetCurrentDirectory(oldDirectory);
            }
        }
    }

    public abstract class HostConfiguration
    {
        public virtual string Title => "Aoe4ModCli";
        public virtual string LogFileName => "Aoe4ModCli.log";
        public virtual string SettingsPathName => "Aoe4ModCli";
        public virtual ImageSource Icon => null;
        public virtual Stream GetDefaultLayoutStream() => Stream.Null;

        internal static Type Bind(Type contract)
        {
            const string name = "Aoe4ModCli.EditorConfiguration";
            var assembly = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName(name), AssemblyBuilderAccess.Run);
            var type = assembly.DefineDynamicModule(name).DefineType(name,
                TypeAttributes.Public | TypeAttributes.Sealed, typeof(HostConfiguration), new[] { contract });
            type.SetCustomAttribute(new CustomAttributeBuilder(
                typeof(ExportAttribute).GetConstructor(new[] { typeof(Type) }), new object[] { contract }));
            type.SetCustomAttribute(new CustomAttributeBuilder(
                typeof(PartCreationPolicyAttribute).GetConstructor(new[] { typeof(CreationPolicy) }),
                new object[] { CreationPolicy.Shared }));
            return type.CreateType();
        }
    }
}

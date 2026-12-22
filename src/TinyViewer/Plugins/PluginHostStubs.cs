using System;
using System.Collections.Generic;

namespace TinyViewer.Plugins
{
    internal interface IPluginSettingsHost
    {
        IReadOnlyList<PluginDescriptor> GetAllPlugins();
        void ApplyPluginStates(IDictionary<string, bool> states);
        void RefreshCatalog();
    }

    internal sealed class NullPluginSettingsHost : IPluginSettingsHost
    {
        internal static readonly NullPluginSettingsHost Instance = new NullPluginSettingsHost();

        public IReadOnlyList<PluginDescriptor> GetAllPlugins() => Array.Empty<PluginDescriptor>();
        public void ApplyPluginStates(IDictionary<string, bool> states) { }
        public void RefreshCatalog() { }
    }
}

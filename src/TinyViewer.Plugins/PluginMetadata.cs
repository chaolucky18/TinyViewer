namespace TinyViewer.Plugins
{
    public sealed class PluginDescriptor
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Version { get; set; }
        public string Description { get; set; }
        public string Author { get; set; }
        public PluginKind Kind { get; set; }
        public string Mode { get; set; }
        public string PluginDirectory { get; set; }
        public bool IsFromConfigDirectory { get; set; }
        public bool DefaultEnabled { get; set; }
        public bool Enabled { get; set; }
        public PluginStatus Status { get; set; }
        public string ErrorMessage { get; set; }
    }
}

using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using TeknoParrotUi.Properties;

namespace TeknoParrotUi.Views
{
    /// <summary>
    /// Interaction logic for About.xaml
    /// </summary>
    public partial class About
    {
        private class ComponentInfo
        {
            public string Name { get; set; }
            public string Location { get; set; }
            public string Url { get; set; }

            public string LocalVersion
            {
                get
                {
                    if (!File.Exists(Location))
                        return TeknoParrotUi.Properties.Resources.UpdaterNotInstalled;

                    var fvi = FileVersionInfo.GetVersionInfo(Location);
                    return !string.IsNullOrWhiteSpace(fvi.ProductVersion) ? fvi.ProductVersion : "unknown";
                }
            }
        }

        private static readonly List<ComponentInfo> Components = new List<ComponentInfo>
        {
            new ComponentInfo
            {
                Name = "TeknoParrotUI",
                Location = Assembly.GetExecutingAssembly().Location,
                Url = "https://github.com/teknogods/TeknoParrotUI"
            },
            new ComponentInfo
            {
                Name = "MiceTools",
                Location = Path.Combine("MiceTools", "mice.exe")
            },
            new ComponentInfo
            {
                Name = "LinuxLoader",
                Location = Path.Combine("LinuxLoader", "linuxloader.exe")
            }
        };

        public void UpdateVersions()
        {
            versionText.Text = GameVersion.CurrentVersion;
            components.Items.Clear();
            foreach (var component in Components)
            {
                components.Items.Add(new ListBoxItem
                {
                    Tag = component,
                    Content = $"{component.Name} - {component.LocalVersion}"
                });
            }
        }

        /// <summary>
        /// This is stuff that happens as soon as the UserControl is initialized
        /// </summary>
        public About()
        {
            InitializeComponent();
            UpdateVersions();
        }

        /// <summary>
        /// When clicked, this will open the link for the discord invite
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void PackIcon_MouseLeftButtonDown(object sender, RoutedEventArgs e)
        {
            Process.Start("https://discord.gg/bntkyXZ");
        }

        /// <summary>
        /// When clicked, this will open the link to the patreon page for Teknogods
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void PackIcon_MouseLeftButtonDown_1(object sender, RoutedEventArgs e)
        {
            Process.Start("https://teknoparrot.com");
        }

        /// <summary>
        /// When clicked, this will open the link to the github page for teknogods
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void PackIcon_MouseLeftButtonDown_2(object sender, RoutedEventArgs e)
        {
            Process.Start("https://github.com/teknogods/");
        }

        private void Components_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (components.SelectedItem == null)
                return;

            var component = (ComponentInfo)((ListBoxItem)components.SelectedItem).Tag;
            if (component != null && !string.IsNullOrWhiteSpace(component.Url))
                Process.Start(component.Url);
        }
    }
}

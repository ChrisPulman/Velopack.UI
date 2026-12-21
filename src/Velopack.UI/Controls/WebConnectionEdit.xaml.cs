// <copyright file="WebConnectionEdit.xaml.cs" company="Chris Pulman">
// Copyright (c) 2019-2026 Chris Pulman and contributors. All rights reserved.
// Chris Pulman and contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.
// </copyright>

using System.Diagnostics;
using System.Runtime.Versioning;
using System.Windows;
using System.Windows.Controls;

namespace Velopack.UI;

/// <summary>
/// WebConnectionEdit.
/// </summary>
/// <seealso cref="Window" />
/// <seealso cref="System.Windows.Markup.IComponentConnector" />
/// <seealso cref="System.Windows.Markup.IStyleConnector" />
[SupportedOSPlatform("windows10.0.19041.0")]
public partial class WebConnectionEdit
{
    /// <summary>
    /// Initializes a new instance of the <see cref="WebConnectionEdit"/> class.
    /// </summary>
    public WebConnectionEdit() => this.InitializeComponent();

    private void Button_Click(object sender, RoutedEventArgs e)
    {
        this.DialogResult = true;
        this.Close();
    }

    private async void GitHubCliSignIn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: TextBlock status } button)
        {
            return;
        }

        button.IsEnabled = false;
        status.Visibility = Visibility.Visible;
        status.Text = "Checking the saved sign-in. If a terminal opens, press Enter when prompted and wait for it to finish.";
        try
        {
            await GitHubCliReleasePublisher.SignInAsync();
            status.Text = "GitHub CLI is signed in. Velopack UI will reuse this sign-in.";
        }
        catch (Exception ex)
        {
            status.Text = ex.Message;
        }
        finally
        {
            button.IsEnabled = true;
        }
    }

    private void Hyperlink_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("https://docs.aws.amazon.com/AmazonS3/latest/userguide/bucketnamingrules.html") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Unable to open the bucket naming guide: {ex.Message}", "Bucket naming guide", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}

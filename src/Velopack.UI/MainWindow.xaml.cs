// <copyright file="MainWindow.xaml.cs" company="Chris Pulman">
// Copyright (c) 2019-2026 Chris Pulman and contributors. All rights reserved.
// Chris Pulman and contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.
// </copyright>

using System.ComponentModel;
using System.Runtime.Versioning;
using System.Windows;
using System.Windows.Data;
using CrissCross;
using CrissCross.WPF.UI.Appearance;
using ReactiveUI;
using ReactiveUI.Primitives.Disposables;
using Splat;

namespace Velopack.UI;

/// <summary>
/// Interaction logic for MainWindow.xaml.
/// </summary>
[SupportedOSPlatform("windows10.0.19041.0")]
public partial class MainWindow
{
    /// <summary>
    /// Initializes a new instance of the <see cref="MainWindow"/> class.
    /// </summary>
    public MainWindow()
    {
        SystemThemeWatcher.Watch(this);
        this.InitializeComponent();
        this.WhenActivated((MultipleDisposable _) =>
        {
            this.NavigateToView(typeof(MainViewModel));
            this.SetBinding(TitleProperty, new Binding(nameof(MainViewModel.WindowTitle))
            {
                Source = Locator.Current.GetService<MainViewModel>(),
            });
        });

        this.Closing += OnClosing;
    }

    private static void OnClosing(object? sender, CancelEventArgs e)
    {
        var vm = Locator.Current.GetService<MainViewModel>();
        if (vm?.IsBusy == true)
        {
            e.Cancel = true;
            MessageBox.Show("Cancel package creation before closing the application.", "Package creation in progress", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (vm?.HasUnsavedChanges != true)
        {
            return;
        }

        var rslt = MessageBox.Show("Save changes before exit?", "Velopack UI", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        if (rslt == MessageBoxResult.Cancel)
        {
            e.Cancel = true;
            return;
        }

        if (rslt != MessageBoxResult.Yes)
        {
            return;
        }

        vm.Save();
        e.Cancel = vm.HasUnsavedChanges;
    }
}

// <copyright file="CertumCodeWindow.xaml.cs" company="Chris Pulman">
// Copyright (c) 2019-2026 Chris Pulman and contributors. All rights reserved.
// Chris Pulman and contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.
// </copyright>

using System.Windows;
using Velopack.UI.Helpers;

namespace Velopack.UI;

internal static class CertumCodeDialog
{
    public static (string Account, string Code)? Prompt(Window? owner, string? account)
    {
        var dialog = new CertumCodeWindow(account)
        {
            Owner = owner,
            WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
        };

        try
        {
            return dialog.ShowDialog() == true ? (dialog.Account, dialog.Code) : null;
        }
        finally
        {
            dialog.ClearCode();
        }
    }
}

internal partial class CertumCodeWindow
{
    public CertumCodeWindow(string? account)
    {
        this.InitializeComponent();
        this.AccountInput.Text = account ?? string.Empty;
        this.Loaded += (_, _) => (string.IsNullOrWhiteSpace(this.Account) ? (UIElement)this.AccountInput : this.CodeInput).Focus();
    }

    public string Account => this.AccountInput.Text.Trim();

    public string Code => this.CodeInput.Password;

    public void ClearCode() => this.CodeInput.Clear();

    private void Accept_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(this.Account))
        {
            this.ValidationMessage.Text = "Enter your email address or username.";
            this.ValidationMessage.Visibility = Visibility.Visible;
            this.AccountInput.Focus();
            return;
        }

        if (!SimplySignSigning.IsCertumCode(this.Code))
        {
            this.ValidationMessage.Text = "Enter exactly six digits (0–9).";
            this.ValidationMessage.Visibility = Visibility.Visible;
            this.CodeInput.Focus();
            return;
        }

        this.DialogResult = true;
    }

}

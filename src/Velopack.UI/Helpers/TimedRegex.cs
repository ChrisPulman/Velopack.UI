// <copyright file="TimedRegex.cs" company="Chris Pulman">
// Copyright (c) 2019-2026 Chris Pulman and contributors. All rights reserved.
// Chris Pulman and contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.
// </copyright>

using System.Text.RegularExpressions;

namespace Velopack.UI.Helpers;

/// <summary>Creates and evaluates user-supplied regular expressions with a timeout.</summary>
internal static class TimedRegex
{
    // User-supplied patterns are intentional; bounded execution limits excessive backtracking.
#pragma warning disable SES1303
    internal static Regex Create(string pattern, RegexOptions options, TimeSpan timeout) => new(pattern, options, timeout);

    internal static bool IsMatch(string input, string pattern, RegexOptions options, TimeSpan timeout) => Regex.IsMatch(input, pattern, options, timeout);
#pragma warning restore SES1303
}

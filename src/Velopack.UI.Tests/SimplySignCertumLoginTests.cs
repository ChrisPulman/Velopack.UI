// <copyright file="SimplySignCertumLoginTests.cs" company="Chris Pulman">
// Copyright (c) 2019-2026 Chris Pulman and contributors. All rights reserved.
// Chris Pulman and contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.
// </copyright>

using System.Net;
using System.Net.Sockets;
using System.IO;
using System.Text;
using Velopack.UI.Helpers;

namespace Velopack.UI.Tests;

/// <summary>Exercises the Certum sign-in integration with a loopback CAS fixture.</summary>
public sealed class SimplySignCertumLoginTests
{
    /// <summary>Checks that a prompted account and code reach the provider and its access token is returned.</summary>
    /// <returns>A task that completes after the assertions.</returns>
    [Test]
    public async Task PrepareCertumAccessTokenAsync_CasLogin_ReturnsExchangedToken()
    {
        using var portReservation = new TcpListener(IPAddress.Loopback, 0);
        portReservation.Start();
        var port = ((IPEndPoint)portReservation.LocalEndpoint).Port;
        portReservation.Stop();

        var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();
        var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var model = new VelopackModel
        {
            SafeSignProvider = "certum",
            SimplySignEmail = "unused@example.invalid",
            SafeSignEnvironment = $"CERTUM_SIMPLYSIGN_ENDPOINT=http://127.0.0.1:{port}/",
        };

        var fixture = RunFixtureAsync(listener, timeout.Token);
        try
        {
            var token = await SimplySignSigning.PrepareCertumAccessTokenAsync(model, "123456", timeout.Token, "prompted@example.invalid");
            await fixture;
            await Assert.That(token).IsEqualTo("fixture-access");
        }
        finally
        {
            await timeout.CancelAsync();
            try
            {
                await fixture;
            }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested)
            {
            }

            listener.Close();
            timeout.Dispose();
        }
    }

    private static async Task RunFixtureAsync(HttpListener listener, CancellationToken cancellationToken)
    {
        var authorize = await listener.GetContextAsync().WaitAsync(cancellationToken);
        await Assert.That(authorize.Request.HttpMethod).IsEqualTo("GET");
        await Assert.That(authorize.Request.Url!.AbsolutePath).IsEqualTo("/idp/oauth2.0/authorize");
        await RespondAsync(authorize, 200, "<html><input name=\"execution\" value=\"fixture-execution\"></html>", "text/html");

        var submit = await listener.GetContextAsync().WaitAsync(cancellationToken);
        using var reader = new StreamReader(submit.Request.InputStream, Encoding.UTF8);
        var form = await reader.ReadToEndAsync(cancellationToken);
        await Assert.That(submit.Request.HttpMethod).IsEqualTo("POST");
        await Assert.That(submit.Request.Url!.AbsolutePath).IsEqualTo("/idp/login");
        await Assert.That(form).Contains("username=prompted%40example.invalid");
        await Assert.That(form).Contains("password=123456");
        await Assert.That(form).Contains("execution=fixture-execution");
        submit.Response.StatusCode = 302;
        submit.Response.RedirectLocation = "/redirect?code=fixture-code";
        submit.Response.Close();

        var exchange = await listener.GetContextAsync().WaitAsync(cancellationToken);
        await Assert.That(exchange.Request.HttpMethod).IsEqualTo("POST");
        await Assert.That(exchange.Request.Url!.AbsolutePath).IsEqualTo("/idp/oauth2.0/accessToken");
        await Assert.That(exchange.Request.QueryString["code"]).IsEqualTo("fixture-code");
        await RespondAsync(exchange, 200, "{\"access_token\":\"fixture-access\",\"expires_in\":1800}", "application/json");
    }

    private static async Task RespondAsync(HttpListenerContext context, int status, string body, string contentType)
    {
        var bytes = Encoding.UTF8.GetBytes(body);
        context.Response.StatusCode = status;
        context.Response.ContentType = contentType;
        context.Response.ContentLength64 = bytes.Length;
        await context.Response.OutputStream.WriteAsync(bytes);
        context.Response.Close();
    }
}

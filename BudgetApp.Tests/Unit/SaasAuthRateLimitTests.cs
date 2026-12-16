using System.Net;
using System.Text;
using BudgetApp.Core.Configuration;
using BudgetApp.Web.Hosting;
using Microsoft.AspNetCore.Http;

namespace BudgetApp.Tests.Unit;

public class SaasAuthRateLimitTests
{
    [Fact]
    public async Task IpLimit_BlocksTheThirdAuthRequest()
    {
        var limiters = new SaasAuthRateLimiters(new SaasRateLimitOptions
        {
            AuthPermitLimit = 2,
            AuthWindowMinutes = 10,
            AuthEmailPermitLimit = 10,
            AuthEmailWindowMinutes = 60
        });
        var middleware = new SaasAuthRateLimitMiddleware(_ => Task.CompletedTask);

        Assert.Equal(StatusCodes.Status200OK, await SendAsync(middleware, limiters, "GET", "/login", null));
        Assert.Equal(StatusCodes.Status200OK, await SendAsync(middleware, limiters, "GET", "/login", null));
        Assert.Equal(StatusCodes.Status429TooManyRequests, await SendAsync(middleware, limiters, "GET", "/signup", null));
    }

    [Fact]
    public async Task EmailLimit_BlocksTheThirdSignupPost_ForTheSameAddress()
    {
        var limiters = new SaasAuthRateLimiters(new SaasRateLimitOptions
        {
            AuthPermitLimit = 100,
            AuthWindowMinutes = 10,
            AuthEmailPermitLimit = 2,
            AuthEmailWindowMinutes = 60
        });
        var middleware = new SaasAuthRateLimitMiddleware(_ => Task.CompletedTask);
        const string form = "Email=ada%40example.com&Password=short";

        Assert.Equal(StatusCodes.Status200OK, await SendAsync(middleware, limiters, "POST", "/signup", form));
        Assert.Equal(StatusCodes.Status200OK, await SendAsync(middleware, limiters, "POST", "/forgot-password", form));
        Assert.Equal(StatusCodes.Status429TooManyRequests, await SendAsync(middleware, limiters, "POST", "/verify-email", form));
    }

    private static async Task<int> SendAsync(
        SaasAuthRateLimitMiddleware middleware,
        SaasAuthRateLimiters limiters,
        string method,
        string path,
        string? form)
    {
        var context = new DefaultHttpContext();
        context.Request.Method = method;
        context.Request.Path = path;
        context.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.8");
        context.Response.StatusCode = StatusCodes.Status200OK;
        if (form != null)
        {
            var bytes = Encoding.UTF8.GetBytes(form);
            context.Request.ContentType = "application/x-www-form-urlencoded";
            context.Request.Body = new MemoryStream(bytes);
            context.Request.ContentLength = bytes.Length;
        }

        await middleware.InvokeAsync(context, limiters);
        return context.Response.StatusCode;
    }
}

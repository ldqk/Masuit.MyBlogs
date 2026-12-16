using System.Text;
using System.Text.RegularExpressions;
using System.Web;
using Hangfire;
using Masuit.MyBlogs.Core.Configs;
using Masuit.MyBlogs.Core.Extensions.Hangfire;
using Masuit.Tools.Extension.Object;
using Microsoft.Net.Http.Headers;
using SameSiteMode = Microsoft.AspNetCore.Http.SameSiteMode;

namespace Masuit.MyBlogs.Core.Extensions.Firewall;

/// <summary>
/// 请求拦截器
/// </summary>
public class RequestInterceptMiddleware
{
    private readonly RequestDelegate _next;
    private readonly IRequestLogger _requestLogger;
    private readonly IFirewallService _firewallService;
    private readonly IBackgroundJobClient _jobClient;
    /// <summary>
    /// 构造函数
    /// </summary>
    /// <param name="next"></param>
    /// <param name="requestLogger"></param>
    /// <param name="firewallService"></param>
    /// <param name="jobClient"></param>
    public RequestInterceptMiddleware(RequestDelegate next, IRequestLogger requestLogger, IFirewallService firewallService, IBackgroundJobClient jobClient)
    {
        _next = next;
        _requestLogger = requestLogger;
        _firewallService = firewallService;
        _jobClient = jobClient;
    }

    public Task Invoke(HttpContext context)
    {
        var request = context.Request;

        //启用读取request
        request.EnableBuffering();
        if (!AppConfig.EnableIPDirect && request.Host.Host.MatchInetAddress() && !request.Host.Host.IsPrivateIP())
        {
            context.Response.Redirect("https://www.baidu.com", true);

            //context.Response.StatusCode = 404;
            return Task.CompletedTask;
        }

        var ip = context.Connection.RemoteIpAddress!.ToString();
        var path = HttpUtility.UrlDecode(request.Path + request.QueryString, Encoding.UTF8);
        var requestUrl = HttpUtility.UrlDecode(request.Scheme + "://" + request.Host + path);
        var match = Regex.Match(path ?? "", CommonHelper.BanRegex);
        if (match.Length > 0)
        {
            _firewallService.AddIntercept(new IpInterceptLog
            {
                IP = ip,
                RequestUrl = requestUrl,
                Time = DateTime.Now,
                Referer = request.Headers[HeaderNames.Referer],
                UserAgent = request.Headers[HeaderNames.UserAgent],
                Remark = $"检测到敏感词拦截：{match.Value}",
                Address = request.Location(),
                HttpVersion = request.Protocol,
                Headers = new
                {
                    request.Protocol,
                    request.Headers
                }.ToJsonString()
            });
            context.Response.StatusCode = 404;
            context.Response.ContentType = "text/html; charset=utf-8";
            return context.Response.WriteAsync("参数不合法！", Encoding.UTF8);
        }

        if (!context.Session.TryGetValue("session", out _) && !context.Request.IsRobot())
        {
            context.Session.Set("session", 0);
            var referer = context.Request.Headers[HeaderNames.Referer].ToString();
            if (!string.IsNullOrEmpty(referer))
            {
                try
                {
                    new Uri(referer); //判断是不是一个合法的referer
                    if (!referer.Contains(context.Request.Host.Value) && !referer.Contains(new[]
                        {
                            "baidu.com",
                            "google",
                            "sogou",
                            "so.com",
                            "bing.com",
                            "sm.cn",
                            "sohu.com",
                            "soso.com",
                            "sogou.com",
                            "telegram.org",
                            "t.me",
                            "twitter.com",
                            "facebook.com",
                            "github.com",
                            "gitee.com",
                            "gitlab.com",
                            "gitee.io",
                        }))
                    {
                        _jobClient.Enqueue<IHangfireBackJob>(job => job.UpdateLinkWeight(referer, ip));
                    }
                }
                catch
                {
                    context.Response.StatusCode = 405;
                    context.Response.ContentType = "text/html; charset=utf-8";
                    return context.Response.WriteAsync("您的浏览器不支持访问本站！", Encoding.UTF8);
                }
            }
        }

        if (!context.Request.IsRobot())
        {
            if (request.QueryString.HasValue && request.QueryString.Value.Contains("="))
            {
                var q = request.QueryString.Value.Trim('?');
                requestUrl = requestUrl.Replace(q, q.Split('&').Where(s => !s.StartsWith("cid") && !s.StartsWith("uid")).Join("&"));
            }

            _requestLogger.Log(ip, requestUrl, context.Request.Headers[HeaderNames.UserAgent], context.Session.Id);
        }

        if (string.IsNullOrEmpty(context.Session.Get<string>(SessionKey.TimeZone)))
        {
            context.Session.Set(SessionKey.TimeZone, context.Connection.RemoteIpAddress.GetClientTimeZone());
        }

        if (!context.Request.Cookies.ContainsKey(SessionKey.RawIP))
        {
            context.Response.Cookies.Append(SessionKey.RawIP, ip.Base64Encrypt(), new CookieOptions
            {
                Expires = DateTimeOffset.Now.AddDays(1),
                SameSite = SameSiteMode.Lax
            });
        }

        return _next(context);
    }
}

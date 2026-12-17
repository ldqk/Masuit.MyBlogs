using System.Net;
using System.Diagnostics;
using System.Text.RegularExpressions;
using Masuit.Tools.Extension.Object;
using Masuit.Tools.Files;
using Masuit.Tools.Logging;
using Polly;
using SkiaSharp;

namespace Masuit.MyBlogs.Core.Extensions.UEditor;

/// <summary>
/// Crawler 的摘要说明
/// </summary>
public class CrawlerHandler(HttpContext context) : Handler(context)
{
    private readonly HttpClient _httpClient = context.RequestServices.GetRequiredService<IHttpClientFactory>().CreateClient();
    private readonly IConfiguration _configuration = context.RequestServices.GetRequiredService<IConfiguration>();

    public override async Task<string> Process()
    {
        var form = await Request.ReadFormAsync();
        string[] sources = form["source[]"];
        if (sources is { Length: > 0 })
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(sources.Length * 2));
            return WriteJson(new
            {
                state = "SUCCESS",
                list = await sources.SelectAsync(async s =>
                {
                    var crawler = new Crawler(s, _httpClient, _configuration);
                    var fetch = await Policy<Crawler>.Handle<ObjectDisposedException>().RetryAsync(3).WrapAsync(Policy<Crawler>.Handle<ObjectDisposedException>().FallbackAsync(crawler)).ExecuteAsync(() => crawler.Fetch(cts.Token));
                    return new
                    {
                        state = fetch.State,
                        source = fetch.SourceUrl,
                        url = fetch.ServerUrl
                    };
                })
            });
        }

        return WriteJson(new
        {
            state = "参数错误：没有指定抓取源"
        });
    }
}

public class Crawler(string sourceUrl, HttpClient httpClient, IConfiguration configuration)
{
    public string SourceUrl { get; set; } = sourceUrl;

    public string ServerUrl { get; set; }

    public string State { get; set; }

    public async Task<Crawler> Fetch(CancellationToken token)
    {
        if (!SourceUrl.IsExternalAddress())
        {
            State = "INVALID_URL";
            return this;
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, configuration["HttpClientProxy:UriPrefix"] + SourceUrl);
        request.Headers.Referrer = new Uri(SourceUrl);
        HttpResponseMessage fetched;
        try
        {
            fetched = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        }
        catch (HttpRequestException e)
        {
            LogManager.Error(e.Demystify());
            State = "远程请求失败";
            return this;
        }
        using var response = fetched;
        if (response.StatusCode != HttpStatusCode.OK)
        {
            State = "远程地址返回了错误的状态码：" + response.StatusCode;
            return this;
        }

        var maxSize = UeditorConfig.GetInt("catcherMaxSize");
        if (response.Content.Headers.ContentLength > maxSize)
        {
            State = "文件大小超出服务器限制";
            return this;
        }

        await using var remote = await response.Content.ReadAsStreamAsync(token);
        await using var stream = new PooledMemoryStream();
        var buffer = new byte[81920];
        int read;
        while ((read = await remote.ReadAsync(buffer, token)) > 0)
        {
            if (stream.Length + read > maxSize)
            {
                State = "文件大小超出服务器限制";
                return this;
            }
            await stream.WriteAsync(buffer.AsMemory(0, read), token);
        }

        stream.Position = 0;
        var isSvg = SafeSvg.IsSafe(stream);
        using var codec = isSvg ? null : SKCodec.Create(stream);
        if (codec == null && !isSvg)
        {
            State = "不支持的文件格式";
            return this;
        }

        var fileName = Path.GetFileNameWithoutExtension(new Uri(SourceUrl).AbsolutePath).Next(s => Regex.Matches(s, @"\w+").LastOrDefault()?.Value);
        ServerUrl = PathFormatter.Format(fileName, "/" + CommonHelper.SystemSettings.GetOrAdd("UploadPath", "upload").Trim('/', '\\') + UeditorConfig.GetString("catcherPathFormat")) + (isSvg ? ".svg" : ".webp");
        if (!isSvg)
        {
            if ((long)codec.Info.Width * codec.Info.Height > 40_000_000)
            {
                ServerUrl = null;
                State = "图片尺寸超出服务器限制";
                return this;
            }
            using var bmp = SKBitmap.Decode(codec);
            if (bmp == null)
            {
                ServerUrl = null;
                State = "不支持的文件格式";
                return this;
            }
            using var skData = bmp.Encode(SKEncodedImageFormat.Webp, 100);
            stream.SetLength(0);
            stream.Position = 0;
            skData.SaveTo(stream);
        }

        stream.Position = 0;
        var savePath = AppContext.BaseDirectory + "wwwroot" + ServerUrl;
        await stream.SaveFileAsync(savePath);
        State = "SUCCESS";
        return this;
    }
}
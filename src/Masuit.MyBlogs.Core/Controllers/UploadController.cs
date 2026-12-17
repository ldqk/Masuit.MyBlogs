using AngleSharp;
using Mammoth;
using Masuit.MyBlogs.Core.Extensions;
using Masuit.MyBlogs.Core.Extensions.Firewall;
using Masuit.MyBlogs.Core.Extensions.UEditor;
using Masuit.Tools.Html;
using Masuit.Tools.Logging;
using Masuit.Tools.Media;
using Masuit.Tools.Mime;
using System.Diagnostics;
using System.Text.RegularExpressions;
using Configuration = AngleSharp.Configuration;

namespace Masuit.MyBlogs.Core.Controllers;

/// <summary>
/// 文件上传
/// </summary>
[ApiExplorerSettings(IgnoreApi = true)]
[ServiceFilter(typeof(FirewallAttribute))]
public sealed class UploadController : Controller
{
    public IWebHostEnvironment HostEnvironment { get; set; }

    private ActionResult ResultData(object data, bool isTrue = true, string message = "")
    {
        return Json(new
        {
            Success = isTrue,
            Message = message,
            Data = data
        });
    }

    #region Word上传转码

    /// <summary>
    /// 上传Word转码
    /// </summary>
    /// <returns></returns>
    [HttpPost, DistributedLockFilter,MyAuthorize]
    public async Task<ActionResult> UploadWord(CancellationToken cancellationToken)
    {
        var form = await Request.ReadFormAsync(cancellationToken);
        var files = form.Files;
        if (files.Count <= 0)
        {
            return ResultData(null, false, "请先选择您需要上传的文件!");
        }

        var file = files[0];
        string fileName = file.FileName;
        if (!Regex.IsMatch(Path.GetExtension(fileName), "doc|docx"))
        {
            return ResultData(null, false, "文件格式不支持，只能上传doc或者docx的文档!");
        }

        var html = await SaveAsHtml(file);
        if (html.Length < 10)
        {
            return ResultData(null, false, "读取文件内容失败，请检查文件的完整性，建议另存后重新上传！");
        }

        if (html.Length > 1000000)
        {
            return ResultData(null, false, "文档内容超长，服务器拒绝接收，请优化文档内容后再尝试重新上传！");
        }

        return ResultData(new
        {
            Title = Path.GetFileNameWithoutExtension(fileName),
            Content = html
        });
    }

    private async Task<string> SaveAsHtml(IFormFile file)
    {
        await using var ms = file.OpenReadStream();
        var converter = new DocumentConverter();
        var html = converter.ConvertToHtml(ms).Value;
        var context = BrowsingContext.New(Configuration.Default);
        var doc = context.OpenAsync(req => req.Content(html)).Result;
        var body = doc.Body;
        var nodes = body.GetElementsByTagName("img");
        foreach (var img in nodes.Select(x => x.Attributes["src"]))
        {
            var attr = img.Value;
            var strs = attr.Split(",");
            var base64 = strs[1];
            var ext = strs[0].Split(";")[0].Split("/")[1];
            if (!"jpg;jpeg;bmp;png;gif;webp".Contains(ext,StringComparison.CurrentCultureIgnoreCase))
            {
                img.Value = "/Assets/images/404/4043.jpg";
                continue;
            }

            var bytes = Convert.FromBase64String(base64);
            await using var image = new PooledMemoryStream(bytes);
            var imageType = image.GetImageType();
            if (imageType is null or ImageFormat.Svg)
            {
                img.Value = "/Assets/images/404/4043.jpg";
            }
            else
            {
                var imgFile = $"{SnowFlake.NewId}.{ext}";
                var path = Path.Combine(HostEnvironment.WebRootPath, CommonHelper.SystemSettings.GetOrAdd("UploadPath", "upload").Trim('/', '\\'), "images", imgFile);
                var dir = Path.GetDirectoryName(path);
                Directory.CreateDirectory(dir);
                await using var fs = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite);
                await image.CopyToAsync(fs);
                img.Value = path[HostEnvironment.WebRootPath.Length..].Replace("\\", "/");
            }
        }

        return body.InnerHtml.HtmlSanitizerCustom(attributes: ["dir", "lang"]);
    }

    private static async Task SaveFile(IFormFile file, string path)
    {
        var dir = Path.GetDirectoryName(path);
        Directory.CreateDirectory(dir);
        await using var fs = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite);
        await file.CopyToAsync(fs);
    }

    #endregion Word上传转码

    /// <summary>
    /// UEditor文件上传处理
    /// </summary>
    /// <returns></returns>
    [Route("fileuploader")]
    public async Task<ActionResult> UeditorFileUploader()
    {
        UserInfoDto user = HttpContext.Session.Get<UserInfoDto>(SessionKey.UserInfo) ?? new UserInfoDto();
        var action = Request.Query["action"].ToString() switch //通用
        {
            "config" => (Handler)new ConfigHandler(HttpContext),
            "uploadimage" => new UploadHandler(HttpContext, new UploadConfig()
            {
                AllowExtensions = UeditorConfig.GetStringList("imageAllowFiles"),
                PathFormat = "/" + CommonHelper.SystemSettings.GetOrAdd("UploadPath", "upload").Trim('/', '\\') + UeditorConfig.GetString("imagePathFormat"),
                SizeLimit = UeditorConfig.GetInt("imageMaxSize"),
                UploadFieldName = UeditorConfig.GetString("imageFieldName")
            }),
            "uploadscrawl" => new UploadHandler(HttpContext, new UploadConfig()
            {
                AllowExtensions =
                [
                    ".png",".jpg",".jpeg",".gif",".bmp",".webp"
                ],
                PathFormat = "/" + CommonHelper.SystemSettings.GetOrAdd("UploadPath", "upload").Trim('/', '\\') + UeditorConfig.GetString("scrawlPathFormat"),
                SizeLimit = UeditorConfig.GetInt("scrawlMaxSize"),
                UploadFieldName = UeditorConfig.GetString("scrawlFieldName"),
                Base64 = true,
                Base64Filename = "scrawl.png"
            }),
            "catchimage" => new CrawlerHandler(HttpContext),
            _ => new NotSupportedHandler(HttpContext)
        };

        if (user.IsAdmin)
        {
            switch (Request.Query["action"])//管理员用
            {
                //case "uploadvideo":
                //    action = new UploadHandler(context, new UploadConfig()
                //    {
                //        AllowExtensions = UeditorConfig.GetStringList("videoAllowFiles"),
                //        PathFormat =  "/" + CommonHelper.SystemSettings.GetOrAdd("UploadPath", "upload") + UeditorConfig.GetString("videoPathFormat"),
                //        SizeLimit = UeditorConfig.GetInt("videoMaxSize"),
                //        UploadFieldName = UeditorConfig.GetString("videoFieldName")
                //    });
                //    break;
                case "uploadfile":
                    action = new UploadHandler(HttpContext, new UploadConfig()
                    {
                        AllowExtensions = UeditorConfig.GetStringList("fileAllowFiles"),
                        PathFormat = "/" + CommonHelper.SystemSettings.GetOrAdd("UploadPath", "upload").Trim('/', '\\') + UeditorConfig.GetString("filePathFormat"),
                        SizeLimit = UeditorConfig.GetInt("fileMaxSize"),
                        UploadFieldName = UeditorConfig.GetString("fileFieldName")
                    });
                    break;

                    //case "listimage":
                    //    action = new ListFileManager(context, CommonHelper.SystemSettings.GetOrAdd("UploadPath", "/upload") + UeditorConfig.GetString("imageManagerListPath"), UeditorConfig.GetStringList("imageManagerAllowFiles"));
                    //    break;
                    //case "listfile":
                    //    action = new ListFileManager(context, CommonHelper.SystemSettings.GetOrAdd("UploadPath", "/upload") + UeditorConfig.GetString("fileManagerListPath"), UeditorConfig.GetStringList("fileManagerAllowFiles"));
                    //    break;
            }
        }

        string result = await action.Process();
        return Content(result, ContentType.Json);
    }

    /// <summary>
    /// 上传文件
    /// </summary>
    /// <param name="imagebedClient"></param>
    /// <param name="file"></param>
    /// <param name="cancellationToken"></param>
    /// <returns></returns>
    [HttpPost("upload"), ApiExplorerSettings(IgnoreApi = false), DistributedLockFilter,MyAuthorize]
    public async Task<ActionResult> UploadFile(IFormFile file, CancellationToken cancellationToken)
    {
        string path;
        var extension = Path.GetExtension(file.FileName);
        string filename = SnowFlake.GetInstance().GetUniqueId() + extension;
        var pathBase = CommonHelper.SystemSettings.GetOrAdd("UploadPath", "upload").Trim('/', '\\');
        if (extension.Equals(".svg", StringComparison.OrdinalIgnoreCase))
        {
            await using var svg = file.OpenReadStream();
            if (!SafeSvg.IsSafe(svg))
            {
                return ResultData(null, false, "SVG 文件不安全、格式错误或超过大小限制！");
            }

            path = Path.Combine(HostEnvironment.WebRootPath, pathBase, "images", filename);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
                await svg.CopyToAsync(output, cancellationToken);
                return ResultData(path[HostEnvironment.WebRootPath.Length..].Replace("\\", "/"));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                LogManager.Error(e.Demystify());
                return ResultData(null, false, "文件上传失败！");
            }
        }

        switch (file.ContentType)
        {
            case var _ when file.ContentType.StartsWith("image"):
                {
                    if (file.ContentType.Equals("image/svg+xml", StringComparison.OrdinalIgnoreCase) ||
                        !new[] { ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp", ".ico" }.Contains(extension, StringComparer.OrdinalIgnoreCase))
                    {
                        return ResultData(null, false, "图片文件扩展名不正确！");
                    }
                    path = Path.Combine(HostEnvironment.WebRootPath, pathBase, "images", filename);
                    break;
                }
            case var _ when file.ContentType.StartsWith("audio") || file.ContentType.StartsWith("video"):
                path = Path.Combine(HostEnvironment.WebRootPath, pathBase, "media", filename);
                break;

            case var _ when file.ContentType.StartsWith("text") || (ContentType.Doc + "," + ContentType.Xls + "," + ContentType.Ppt + "," + ContentType.Pdf).Contains(file.ContentType):
                path = Path.Combine(HostEnvironment.WebRootPath, pathBase, "docs", filename);
                break;

            default:
                return ResultData(null, false, "不支持的文件！");
        }
        try
        {
            await SaveFile(file, path);
            return ResultData(path[HostEnvironment.WebRootPath.Length..].Replace("\\", "/"));
        }
        catch (Exception e)
        {
            LogManager.Error(e.Demystify());
            return ResultData(null, false, "文件上传失败！");
        }
    }
}
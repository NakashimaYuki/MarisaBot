using Marisa.Plugin.Shared.Lxns;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Marisa.StartUp.Controllers;

[ApiController]
public class GoController : Controller
{
    private const string ExpiredHtml = """
        <!DOCTYPE html>
        <html lang="zh-CN">
        <head>
            <meta charset="utf-8">
            <meta name="viewport" content="width=device-width, initial-scale=1.0, viewport-fit=cover">
            <title>链接已过期 · MarisaBot</title>
            <style>
                :root { color-scheme: dark; }
                * { box-sizing: border-box; margin: 0; padding: 0; }
                body {
                    min-height: 100vh;
                    min-height: 100dvh;
                    display: flex;
                    align-items: center;
                    justify-content: center;
                    padding: 20px;
                    font-family: -apple-system, BlinkMacSystemFont, "PingFang SC", "Hiragino Sans GB", "Microsoft YaHei", sans-serif;
                    background: radial-gradient(circle at 20% 10%, #2b1d4a 0%, #0f1224 58%, #090b16 100%);
                    color: #f3f5ff;
                }
                .card {
                    width: 100%;
                    max-width: 420px;
                    padding: 28px 24px;
                    border-radius: 20px;
                    background: rgba(19, 23, 44, 0.88);
                    border: 1px solid rgba(255, 255, 255, 0.12);
                    box-shadow: 0 20px 50px rgba(0, 0, 0, 0.45);
                    text-align: center;
                }
                .badge {
                    display: inline-block;
                    padding: 4px 12px;
                    border-radius: 999px;
                    background: rgba(245, 196, 81, 0.14);
                    border: 1px solid rgba(245, 196, 81, 0.4);
                    color: #f5c451;
                    font-size: 12px;
                    font-weight: 700;
                    letter-spacing: 0.08em;
                    margin-bottom: 14px;
                }
                h1 {
                    font-size: 22px;
                    line-height: 1.35;
                    font-weight: 800;
                    margin-bottom: 10px;
                }
                p {
                    font-size: 14px;
                    line-height: 1.65;
                    color: rgba(235, 240, 255, 0.74);
                    margin-bottom: 18px;
                }
                .steps {
                    text-align: left;
                    background: rgba(255, 255, 255, 0.05);
                    border: 1px solid rgba(255, 255, 255, 0.08);
                    border-radius: 14px;
                    padding: 14px 16px;
                    font-size: 13px;
                    line-height: 1.75;
                    color: rgba(243, 245, 255, 0.88);
                }
                .steps code {
                    padding: 2px 6px;
                    border-radius: 6px;
                    background: rgba(94, 212, 255, 0.14);
                    color: #8ee8ff;
                    font-family: ui-monospace, SFMono-Regular, Menlo, Consolas, monospace;
                    font-size: 12px;
                }
                .foot {
                    margin-top: 18px;
                    font-size: 12px;
                    color: rgba(235, 240, 255, 0.42);
                }
            </style>
        </head>
        <body>
            <main class="card">
                <div class="badge">LINK EXPIRED · 404</div>
                <h1>这个短链已过期或不存在</h1>
                <p>为保护账号与授权安全，MarisaBot 生成的绑定与编辑短链均设有自动过期时间，失效后将无法继续访问。</p>
                <div class="steps">
                    <div>请返回 QQ 对话重新获取新链接：</div>
                    <div>• 绑定查分器：发送 <code>mai bind</code> 或 <code>chu bind</code></div>
                    <div>• 编辑版本总结：发送 <code>mai 版本总结 编辑</code></div>
                </div>
                <div class="foot">MARISA BOT · 安全短链保护</div>
            </main>
        </body>
        </html>
        """;

    /// <summary>
    /// 短链重定向 (302)；过期/不存在返回移动端友好 404 HTML 页
    /// </summary>
    [HttpGet("/go/{code}")]
    public IActionResult Index(string code)
    {
        var url = ShortUrlStore.GetUrl(code);
        if (url == null)
        {
            if (Response != null)
            {
                Response.Headers.CacheControl = "no-store";
            }

            return new ContentResult
            {
                StatusCode = StatusCodes.Status404NotFound,
                ContentType = "text/html; charset=utf-8",
                Content = ExpiredHtml
            };
        }

        return Redirect(url);
    }
}

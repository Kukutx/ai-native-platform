using AiNative.Application.Abstractions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AiNative.Api.Controllers;

/// <summary>
/// 控制器只做协议转换：把 HTTP 请求变成应用层请求并分发，权限、校验、事务都在请求管道里统一处理。
/// 登录在这里明确要求，不只靠全局的兜底策略；公开的接口自己标 [AllowAnonymous]。
/// </summary>
[Authorize]
[ApiController]
[Produces("application/json")]
public abstract class ApiControllerBase : ControllerBase
{
    protected Task<TResponse> SendAsync<TResponse>(IRequest<TResponse> request)
        => HttpContext.RequestServices.GetRequiredService<IRequestDispatcher>().SendAsync(request, HttpContext.RequestAborted);
}

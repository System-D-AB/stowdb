using System;
using Microsoft.AspNetCore.Http;
using Stow.Server.Auth;

namespace Stow.Server.Protocol;

/// <summary>
/// Resolves the calling principal for a protocol endpoint.
///
/// **Every data endpoint goes through this and none may skip it.** Authentication is not a
/// filter that can be forgotten on one route: an endpoint that reads a document without a
/// principal has no authorisation at all, and the omission is invisible in review because the
/// endpoint still works.
/// </summary>
public static class RequestPrincipal
{
    /// <summary>
    /// Throws <see cref="UnauthenticatedException"/> when the request carries no usable
    /// credential. The message never repeats what was sent (B3).
    /// </summary>
    public static Principal Require(HttpContext context)
    {
        // 231: AccessMiddleware authenticated this request already; reuse its principal.
        if (context.Items[Auth.AccessMiddleware.PrincipalKey] is Principal decided)
        {
            return decided;
        }

        var authenticator = context.RequestServices.GetService(typeof(TokenAuthenticator)) as TokenAuthenticator
            ?? throw new InvalidOperationException("TokenAuthenticator is not registered.");

        var result = authenticator.AuthenticateRequest(context);

        if (!result.IsSuccess || result.Principal is null)
            throw new UnauthenticatedException();

        return result.Principal;
    }
}

/// <summary>
/// No usable credential. Distinct from <see cref="UnauthorizedException"/>, which means the
/// caller authenticated and lacks the role — `401` versus `403`, and a caller cannot fix the
/// second by supplying a different token.
/// </summary>
public sealed class UnauthenticatedException : Exception
{
    public UnauthenticatedException()
        : base("A valid bearer credential is required.") { }

    public UnauthenticatedException(string message)
        : base(message) { }
}

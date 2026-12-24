namespace CertOwl.Services;

/// <summary>
/// Shared mapping from Alibaba Cloud V2 (Tea SDK) exceptions to the project's business error
/// codes plus args, used by every Aliyun V2 client (CAS hosting, CDN). TeaException carries a
/// dotted Code (Forbidden.*, SignatureDoesNotMatch, InvalidAccessKeyId.*) and an HTTP
/// StatusCode; TeaUnretryableException/TeaRetryableException wrap network failures.
/// All wording lives in the UI message table.
/// </summary>
public static class AliyunTeaErrors
{
    /// <summary>Maps one Tea exception to the shared code plus args.</summary>
    /// <param name="e">Exception.</param>
    /// <param name="expectedAction">The grant this step needs.</param>
    /// <param name="endpoint">Service endpoint for the network hint.</param>
    /// <returns>Error code and args (args also carry <c>errorCode</c> so they merge into a failed step directly).</returns>
    public static (string Code, Dictionary<string, string> Args) Describe(Exception e, string? expectedAction, string endpoint)
    {
        if (e is Tea.TeaException t)
        {
            var code = t.Code ?? string.Empty;
            if (code.Equals("Forbidden", StringComparison.OrdinalIgnoreCase)
                || code.StartsWith("Forbidden.", StringComparison.OrdinalIgnoreCase)
                || code.Equals("NoPermission", StringComparison.OrdinalIgnoreCase)
                || code.Equals("AccessDenied", StringComparison.OrdinalIgnoreCase)
                || t.StatusCode == 403)
            {
                var args = CommonArgs(DnsCheckCodes.ErrHttpForbidden);
                args["providerErrorCode"] = code;
                args["httpStatus"] = t.StatusCode.ToString();
                args["errorDetail"] = Clip(t.Message);
                args["requestId"] = RequestIdOf(t);
                if (expectedAction != null)
                    args["action"] = expectedAction;
                return (DnsCheckCodes.ErrHttpForbidden, args);
            }
            if (code.Equals("SignatureDoesNotMatch", StringComparison.OrdinalIgnoreCase))
            {
                var args = CommonArgs(DnsCheckCodes.ErrCredential);
                args["providerErrorCode"] = code;
                args["errorDetail"] = Clip(t.Message);
                args["requestId"] = RequestIdOf(t);
                args["cause"] = "sk";
                return (DnsCheckCodes.ErrCredential, args);
            }
            if (code.StartsWith("InvalidAccessKeyId", StringComparison.OrdinalIgnoreCase))
            {
                var args = CommonArgs(DnsCheckCodes.ErrCredential);
                args["providerErrorCode"] = code;
                args["errorDetail"] = Clip(t.Message);
                args["requestId"] = RequestIdOf(t);
                args["cause"] = "ak";
                return (DnsCheckCodes.ErrCredential, args);
            }
            if (code.Equals("NameRepeat", StringComparison.OrdinalIgnoreCase))
            {
                var args = CommonArgs(DnsCheckCodes.ErrNameRepeat);
                args["providerErrorCode"] = code;
                args["httpStatus"] = t.StatusCode.ToString();
                args["errorDetail"] = Clip(t.Message);
                args["requestId"] = RequestIdOf(t);
                return (DnsCheckCodes.ErrNameRepeat, args);
            }
            {
                var args = CommonArgs(DnsCheckCodes.ErrHttp);
                args["providerErrorCode"] = code;
                args["httpStatus"] = t.StatusCode.ToString();
                args["errorDetail"] = Clip(t.Message);
                args["requestId"] = RequestIdOf(t);
                return (DnsCheckCodes.ErrHttp, args);
            }
        }
        if (e is Tea.TeaUnretryableException || e is Tea.TeaRetryableException
            || e.InnerException is System.Net.Http.HttpRequestException or System.Net.Sockets.SocketException)
        {
            var args = CommonArgs(DnsCheckCodes.ErrNetwork);
            args["errorDetail"] = Clip(e.Message);
            args["endpoints"] = endpoint;
            return (DnsCheckCodes.ErrNetwork, args);
        }
        if (e is InvalidOperationException)
        {
            var args = CommonArgs(DnsCheckCodes.ErrState);
            args["errorDetail"] = e.Message;
            return (DnsCheckCodes.ErrState, args);
        }
        {
            var args = CommonArgs(DnsCheckCodes.ErrUnknown);
            args["errorType"] = e.GetType().Name;
            args["errorDetail"] = Clip(e.Message);
            return (DnsCheckCodes.ErrUnknown, args);
        }
    }

    private static string RequestIdOf(Tea.TeaException t)
    {
        if (t.DataResult != null && t.DataResult.TryGetValue("requestId", out var v))
            return v?.ToString() ?? string.Empty;
        return string.Empty;
    }

    private static Dictionary<string, string> CommonArgs(string code) =>
        new() { ["errorCode"] = code, ["provider"] = "Alibaba Cloud" };

    private static string Clip(string? message)
    {
        var text = (message ?? string.Empty).Trim();
        return text.Length > 300 ? text[..300] + "…" : text;
    }
}

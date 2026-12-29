using AlibabaCloud.SDK.Cas20200407.Models;
using CertOwl.Core.Abstractions;
using CertOwl.Core.Models;

namespace CertOwl.CloudPlatforms.Aliyun;

/// <summary>
/// Alibaba Cloud certificate hosting (CAS "upload certificate" store) client on the official V2
/// SDK (AlibabaCloud.SDK.Cas20200407). Request and response shapes verified against SDK 3.3.0
/// by reflection. CAS is a central service (endpoint cas.aliyuncs.com, profile region
/// cn-hangzhou): the credential's Region field is not used, unlike Huawei Cloud's per-region SCM.
/// The store has no "update" call either. Huawei Cloud and Tencent Cloud allow two hosted
/// certificates to share a name, but CAS rejects a duplicate upload with 400 NameRepeat, so the
/// import deletes the same-name certificates first (they are already listed by the orchestration).
/// UploadUserCertificate{Name, Cert, Key} returns the numeric
/// CertId; Cert must carry the FULL chain (leaf first, intermediates appended).
/// ListUserCertificateOrder{OrderType=UPLOAD} lists uploaded certificates with Name and
/// CertificateId, which is how the orchestration finds the previous certificate by its stable
/// name. The RAM action prefix for CAS is yundun-cert (not cas).
/// Errors surface as Tea.TeaException (dotted Code, StatusCode) or TeaUnretryableException
/// (network); the mapping lives in DescribeError.
/// </summary>
internal class AliyunCasScmClient : IScmClient
{
    private const string Endpoint = "cas.aliyuncs.com";

    // Provider display name passed as an arg; the UI translates provider keys to localized labels itself.
    private const string ProviderName = "Alibaba Cloud";

    // Test seam: receives each request object and returns its response (recording fake).
    internal delegate Task<object> SendHandler(object request);

    private readonly SendHandler? _sender;

    /// <summary>Constructor.</summary>
    public AliyunCasScmClient()
    {
    }

    // Test seam: records requests and replays canned responses instead of calling the network.
    internal AliyunCasScmClient(SendHandler sender)
    {
        _sender = sender;
    }

    /// <inheritdoc />
    public string ProviderType => "aliyun";

    /// <inheritdoc />
    /// <remarks>CAS is central (single endpoint), so the credential's region is not required.</remarks>
    public bool RegionRequired => false;

    /// <inheritdoc />
    public string EffectiveRegion(DnsAuthConfig credential) => "cn-hangzhou";

    /// <inheritdoc />
    public string? ActionForStep(string step) => step switch
    {
        SyncCodes.StepScmList => "yundun-cert:ListUserCertificateOrder",
        SyncCodes.StepScmImport => "yundun-cert:UploadUserCertificate",
        SyncCodes.StepScmDeleteOld => "yundun-cert:DeleteUserCertificate",
        _ => null,
    };

    /// <inheritdoc />
    public (string Code, Dictionary<string, string> Args) DescribeError(Exception e, string? region, string? step) =>
        DescribeErrorStatic(e, ActionForStep(step!));

    /// <inheritdoc />
    public async Task<IReadOnlyList<(string Id, string Name)>> ListAsync(DnsAuthConfig credential, CancellationToken ct = default)
    {
        var list = new List<(string, string)>();
        var page = 1L;
        const long size = 50;
        while (true)
        {
            var resp = await Send<ListUserCertificateOrderResponse>(credential, new ListUserCertificateOrderRequest
            {
                OrderType = "UPLOAD",
                CurrentPage = page,
                ShowSize = size,
            });
            var items = resp.Body?.CertificateOrderList ?? new List<ListUserCertificateOrderResponseBody.ListUserCertificateOrderResponseBodyCertificateOrderList>();
            foreach (var c in items)
                if (!string.IsNullOrEmpty(c.CertificateId?.ToString()) && !string.IsNullOrEmpty(c.Name))
                    list.Add((c.CertificateId!.Value.ToString(), c.Name!));
            var total = resp.Body?.TotalCount ?? 0;
            if (page * size >= total || items.Count == 0)
                break;
            page++;
        }
        return list;
    }

    /// <inheritdoc />
    public async Task<string> ImportAsync(DnsAuthConfig credential, string name, string certPem, string keyPem, string chainPem, CancellationToken ct = default)
    {
        // CAS rejects a duplicate name with 400 NameRepeat (no update call exists either),
        // so remove the same-name certificates first; the caller then deletes nothing.
        foreach (var (oldId, oldName) in await ListAsync(credential, ct))
            if (string.Equals(oldName, name, StringComparison.OrdinalIgnoreCase))
                await DeleteAsync(credential, oldId, ct);
        // Cert carries the full chain (leaf first); a leaf-only upload yields a chain that
        // CDNs and browsers will reject, mirroring the Huawei Cloud SCM requirement
        var resp = await Send<UploadUserCertificateResponse>(credential, new UploadUserCertificateRequest
        {
            Name = name,
            Cert = certPem + (chainPem ?? string.Empty),
            Key = keyPem,
        });
        var id = resp.Body?.CertId;
        if (id == null)
            throw new InvalidOperationException("Alibaba Cloud CAS import returned no certificate id.");
        return id.Value.ToString();
    }

    /// <inheritdoc />
    public async Task DeleteAsync(DnsAuthConfig credential, string id, CancellationToken ct = default)
    {
        await Send<DeleteUserCertificateResponse>(credential, new DeleteUserCertificateRequest { CertId = long.Parse(id) });
    }

    // Sends one request: through the recording seam in tests, through the SDK client otherwise.
    private async Task<T> Send<T>(DnsAuthConfig credential, object request)
    {
        if (_sender != null)
            return (T)await _sender(request);
        var client = new AlibabaCloud.SDK.Cas20200407.Client(new AlibabaCloud.OpenApiClient.Models.Config
        {
            AccessKeyId = credential.AccessKeyId,
            AccessKeySecret = credential.AccessKeySecret,
            Endpoint = Endpoint,
        });
        return request switch
        {
            ListUserCertificateOrderRequest r => (T)(object)await client.ListUserCertificateOrderAsync(r),
            UploadUserCertificateRequest r => (T)(object)await client.UploadUserCertificateAsync(r),
            DeleteUserCertificateRequest r => (T)(object)await client.DeleteUserCertificateAsync(r),
            _ => throw new InvalidOperationException($"Unexpected request type {request.GetType().Name}"),
        };
    }

    /// <summary>
    /// Maps a Tea SDK exception to the shared error code plus args (see <see cref="AliyunTeaErrors"/>).
    /// </summary>
    /// <param name="e">Exception.</param>
    /// <param name="expectedAction">The grant this step needs.</param>
    /// <returns>Error code and args.</returns>
    public static (string Code, Dictionary<string, string> Args) DescribeErrorStatic(Exception e, string? expectedAction) =>
        AliyunTeaErrors.Describe(e, expectedAction, Endpoint);

}

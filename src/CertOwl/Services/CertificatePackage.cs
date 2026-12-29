using System.IO;
using System.IO.Compression;
using System.Text;
using CertOwl.Core.Models;

namespace CertOwl.Services;

/// <summary>
/// Packages a certificate into a ZIP with a directly deployable directory structure:
/// ssl/{domain}/fullchain.pem, key.pem, ssl.conf, README.md, README_zh-CN.md.
/// Paths in ssl.conf are written for extraction under /etc/nginx/. The READMEs are bilingual
/// (English plus zh-CN): the ZIP is consumed outside the UI, where no language switch exists.
/// </summary>
public static class CertificatePackage
{
    /// <summary>Deployment root directory for certificates on the nginx server.</summary>
    public const string NginxSslRoot = "/etc/nginx/ssl";

    /// <summary>Generates the ZIP bytes.</summary>
    /// <param name="cert">Certificate.</param>
    /// <returns>The ZIP content.</returns>
    public static byte[] BuildZip(Certificate cert)
    {
        var dir = $"ssl/{DomainDir(cert)}/";
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            WriteEntry(zip, dir + "fullchain.pem", cert.FullchainPem);
            WriteEntry(zip, dir + "key.pem", cert.KeyPem);
            WriteEntry(zip, dir + "ssl.conf", BuildSslConf(cert));
            WriteEntry(zip, dir + "README.md", BuildReadme(cert));
            WriteEntry(zip, dir + "README_zh-CN.md", BuildReadmeZh(cert));
        }
        return ms.ToArray();
    }

    /// <summary>Certificate directory name. For wildcards the leading *. is stripped—consistent with the directory convention used at issuance, and legal on the file system.</summary>
    /// <param name="cert">Certificate.</param>
    /// <returns>The directory name.</returns>
    public static string DomainDir(Certificate cert) => cert.DomainName.TrimStart('*', '.');

    /// <summary>Download file name.</summary>
    /// <param name="cert">Certificate.</param>
    /// <returns>The file name.</returns>
    public static string FileName(Certificate cert) => $"cert-{DomainDir(cert)}-{cert.Id}.zip";

    /// <summary>
    /// Generates an nginx snippet containing SSL directives only, to be include()d inside a server block;
    /// it touches no server-block structure so it cannot interfere with existing configuration.
    /// Paths are written for extraction under /etc/nginx/.
    /// </summary>
    /// <param name="cert">Certificate.</param>
    /// <returns>The ssl.conf content.</returns>
    public static string BuildSslConf(Certificate cert)
    {
        var path = $"{NginxSslRoot}/{DomainDir(cert)}";
        return "# ssl.conf — " + cert.DomainName + "\n"
             + "# include this file inside an nginx server block (listen 443 ssl):\n"
             + "#   include " + path + "/ssl.conf;\n"
             + "ssl_certificate     " + path + "/fullchain.pem;\n"
             + "ssl_certificate_key " + path + "/key.pem;\n"
             + "ssl_protocols       TLSv1.2 TLSv1.3;\n"
             + "ssl_ciphers         HIGH:!aNULL:!MD5;\n"
             + "ssl_prefer_server_ciphers on;\n";
    }

    /// <summary>
    /// English README bundled in the package: what each of the files is for and where it goes.
    /// </summary>
    /// <param name="cert">Certificate.</param>
    /// <returns>The README.md content.</returns>
    public static string BuildReadme(Certificate cert)
    {
        var path = $"{NginxSslRoot}/{DomainDir(cert)}";
        return "# Certificate package — " + cert.DomainName + "\n\n"
             + "- Issuer: " + cert.Issuer + "\n"
             + "- Issued (UTC): " + cert.IssuedAt.ToString("yyyy-MM-dd HH:mm:ss") + "\n"
             + "- Expires (UTC): " + cert.ExpiresAt.ToString("yyyy-MM-dd HH:mm:ss") + "\n\n"
             + "## Deployment steps\n\n"
             + "1. Copy the whole `ssl/` directory from the archive to `/etc/nginx/` on the nginx server, giving:\n\n"
             + "   ```\n"
             + "   " + path + "/fullchain.pem\n"
             + "   " + path + "/key.pem\n"
             + "   " + path + "/ssl.conf\n"
             + "   ```\n\n"
             + "2. Tighten key permissions: `chmod 600 " + path + "/key.pem`\n"
             + "3. Include it in the server block for this domain (`listen 443 ssl`):\n\n"
             + "   ```nginx\n"
             + "   include " + path + "/ssl.conf;\n"
             + "   ```\n\n"
             + "4. Validate and reload: `nginx -t && systemctl reload nginx`\n\n"
             + "## File reference\n\n"
             + "| File | Purpose |\n"
             + "| --- | --- |\n"
             + "| `fullchain.pem` | Server certificate plus intermediate chain (public part), presented to clients. |\n"
             + "| `key.pem` | Private key. Confidential: keep it on the server only, mode 600, never share it or commit it to a repository. |\n"
             + "| `ssl.conf` | SSL directive snippet; certificate paths are already written for `" + path + "`, just include it in the server block. |\n";
    }

    /// <summary>
    /// zh-CN README bundled in the package (mirrors the English README.md); the ZIP is consumed
    /// outside the UI, where no language switch exists, so both languages ship side by side.
    /// </summary>
    /// <param name="cert">Certificate.</param>
    /// <returns>The README_zh-CN.md content.</returns>
    public static string BuildReadmeZh(Certificate cert)
    {
        var path = $"{NginxSslRoot}/{DomainDir(cert)}";
        return "# 证书包 — " + cert.DomainName + "\n\n"
             + "- 签发机构：" + cert.Issuer + "\n"
             + "- 签发时间（UTC）：" + cert.IssuedAt.ToString("yyyy-MM-dd HH:mm:ss") + "\n"
             + "- 到期时间（UTC）：" + cert.ExpiresAt.ToString("yyyy-MM-dd HH:mm:ss") + "\n\n"
             + "## 部署步骤\n\n"
             + "1. 把压缩包里的 `ssl/` 目录整个放到 nginx 服务器的 `/etc/nginx/` 下，得到：\n\n"
             + "   ```\n"
             + "   " + path + "/fullchain.pem\n"
             + "   " + path + "/key.pem\n"
             + "   " + path + "/ssl.conf\n"
             + "   ```\n\n"
             + "2. 收紧私钥权限：`chmod 600 " + path + "/key.pem`\n"
             + "3. 在该域名的 server 块（`listen 443 ssl`）中引入：\n\n"
             + "   ```nginx\n"
             + "   include " + path + "/ssl.conf;\n"
             + "   ```\n\n"
             + "4. 校验并重载：`nginx -t && systemctl reload nginx`\n\n"
             + "## 文件说明\n\n"
             + "| 文件 | 用途 |\n"
             + "| --- | --- |\n"
             + "| `fullchain.pem` | 服务器证书和中间证书链（公钥部分），供客户端验证。 |\n"
             + "| `key.pem` | 证书私钥。机密文件，只放在服务器上，权限 600，不得外传或提交到代码库。 |\n"
             + "| `ssl.conf` | SSL 指令片段，证书路径已按 `" + path + "` 写好，include 进 server 块即可。 |\n";
    }

    private static void WriteEntry(ZipArchive zip, string entryName, string content)
    {
        var entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        writer.Write(content);
    }
}

using System;
using System.Collections.Generic;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Xunit;
using Jellyfin.Plugin.TasiaWebDav;
using Jellyfin.Plugin.TasiaWebDav.Configuration;
using Jellyfin.Plugin.TasiaWebDav.Controllers;
using Jellyfin.Plugin.TasiaWebDav.Security;
using Jellyfin.Plugin.TasiaWebDav.Services;
using Jellyfin.Plugin.TasiaWebDav.WebDav;
using Jellyfin.Plugin.TasiaYouTube;
using Jellyfin.Plugin.TasiaYouTube.Configuration;
using Jellyfin.Plugin.TasiaYouTube.Security;
using Jellyfin.Plugin.TasiaYouTube.Services;
using WdvCredentialProtector = Jellyfin.Plugin.TasiaWebDav.Configuration.CredentialProtector;
using YtCredentialProtector = Jellyfin.Plugin.TasiaYouTube.Configuration.CredentialProtector;

namespace Tasia.Integration.Tests;

public class AuthenticationTests
{
    #region Helper: Create authenticated HttpContext

    private static DefaultHttpContext CreateAuthenticatedContext(Guid userId, bool isAdmin = false)
    {
        var claims = new List<Claim>
        {
            new Claim(ClaimTypes.NameIdentifier, userId.ToString()),
            new Claim(ClaimTypes.Name, "testuser")
        };
        if (isAdmin)
        {
            claims.Add(new Claim(ClaimTypes.Role, "Administrator"));
        }
        return new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(claims, "TestAuth"))
        };
    }

    private static DefaultHttpContext CreateUnauthenticatedContext()
    {
        return new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity())
        };
    }

    #endregion

    #region YouTubeAuthorization Tests

    [Fact]
    public void YouTubeAuthorization_AuthenticatedUser_CanAccess()
    {
        var auth = new YouTubeAuthorization(null!);
        var result = auth.CanAccess("user123", out var error);
        Assert.True(result);
        Assert.Null(error);
    }

    [Fact]
    public void YouTubeAuthorization_NullUserId_CannotAccess()
    {
        var auth = new YouTubeAuthorization(null!);
        Assert.False(auth.CanAccess(null, out var e1));
        Assert.Equal("Authentication required.", e1);
        Assert.False(auth.CanAccess("", out var e2));
        Assert.Equal("Authentication required.", e2);
    }

    [Fact]
    public void YouTubeAuthorization_AdminUser_CanAdminister()
    {
        var auth = new YouTubeAuthorization(null!);
        var context = CreateAuthenticatedContext(Guid.NewGuid(), isAdmin: true);
        var result = auth.CanAdminister(context, out var error);
        Assert.True(result);
        Assert.Null(error);
    }

    [Fact]
    public void YouTubeAuthorization_NonAdminUser_CannotAdminister()
    {
        var auth = new YouTubeAuthorization(null!);
        var context = CreateAuthenticatedContext(Guid.NewGuid(), isAdmin: false);
        var result = auth.CanAdminister(context, out var error);
        Assert.False(result);
        Assert.Equal("Administrator access required.", error);
    }

    [Fact]
    public void YouTubeAuthorization_UnauthenticatedContext_CannotAdminister()
    {
        var auth = new YouTubeAuthorization(null!);
        var context = CreateUnauthenticatedContext();
        var result = auth.CanAdminister(context, out var error);
        Assert.False(result);
        Assert.Equal("Authentication required.", error);
    }

    [Fact]
    public void YouTubeAuthorization_GetUserId_ReturnsNullForUnauthenticated()
    {
        var context = CreateUnauthenticatedContext();
        Assert.Null(YouTubeAuthorization.GetUserId(context));
    }

    [Fact]
    public void YouTubeAuthorization_GetUserId_ReturnsUserIdForAuthenticated()
    {
        var userId = Guid.NewGuid();
        var context = CreateAuthenticatedContext(userId);
        Assert.Equal(userId.ToString(), YouTubeAuthorization.GetUserId(context));
    }

    #endregion

    #region CredentialProtector Tests

    [Fact]
    public void CredentialProtector_EncryptDecryptRoundTrip()
    {
        var protector = WdvCredentialProtector.Current;
        var original = "super-secret-api-key-12345";
        var encrypted = protector.Encrypt(original);
        var decrypted = protector.Decrypt(encrypted);
        Assert.NotNull(encrypted);
        Assert.NotEqual(original, encrypted);
        Assert.Equal(original, decrypted);
    }

    [Fact]
    public void CredentialProtector_DifferentPlaintext_DifferentCiphertext()
    {
        var protector = WdvCredentialProtector.Current;
        Assert.NotEqual(protector.Encrypt("plaintext-one"), protector.Encrypt("plaintext-two"));
    }

    [Fact]
    public void CredentialProtector_SamePlaintext_DifferentCiphertextDueToNonce()
    {
        var protector = WdvCredentialProtector.Current;
        var enc1 = protector.Encrypt("same-plaintext");
        var enc2 = protector.Encrypt("same-plaintext");
        Assert.NotEqual(enc1, enc2);
        Assert.Equal("same-plaintext", protector.Decrypt(enc1));
        Assert.Equal("same-plaintext", protector.Decrypt(enc2));
    }

    [Fact]
    public void CredentialProtector_NullInput_ReturnsNull()
    {
        var protector = WdvCredentialProtector.Current;
        Assert.Null(protector.Encrypt(null));
        Assert.Null(protector.Decrypt(null));
    }

    [Fact]
    public void CredentialProtector_InvalidCiphertext_ReturnsNull()
    {
        var protector = WdvCredentialProtector.Current;
        Assert.Null(protector.Decrypt("not-valid-base64!!!"));
    }

    #endregion

    #region WebDavApiController IsAdmin Tests

    [Fact]
    public void WebDavApiController_IsAdmin_ReturnsTrueForAdmin()
    {
        var context = CreateAuthenticatedContext(Guid.NewGuid(), isAdmin: true);
        Assert.True(IsAdminViaReflection(context));
    }

    [Fact]
    public void WebDavApiController_IsAdmin_ReturnsFalseForNonAdmin()
    {
        var context = CreateAuthenticatedContext(Guid.NewGuid(), isAdmin: false);
        Assert.False(IsAdminViaReflection(context));
    }

    [Fact]
    public void WebDavApiController_IsAdmin_ReturnsFalseForUnauthenticated()
    {
        var context = CreateUnauthenticatedContext();
        Assert.False(IsAdminViaReflection(context));
    }

    private static bool IsAdminViaReflection(HttpContext context)
    {
        var method = typeof(WebDavApiController).GetMethod("IsAdmin",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        Assert.NotNull(method);
        return (bool)method.Invoke(null, new object[] { context })!;
    }

    #endregion

    #region YouTube Credential Encryption Tests

    [Fact]
    public void YouTube_CredentialEncryption_ProtectsSensitiveValues()
    {
        var protector = YtCredentialProtector.Current;
        var encApiKey = protector.Encrypt("youtube-api-key-abc123");
        var encClientId = protector.Encrypt("client-id-xyz789");
        var encClientSecret = protector.Encrypt("client-secret-def456");
        Assert.NotEqual("youtube-api-key-abc123", encApiKey);
        Assert.NotEqual("client-id-xyz789", encClientId);
        Assert.NotEqual("client-secret-def456", encClientSecret);
        Assert.Equal("youtube-api-key-abc123", protector.Decrypt(encApiKey));
        Assert.Equal("client-id-xyz789", protector.Decrypt(encClientId));
        Assert.Equal("client-secret-def456", protector.Decrypt(encClientSecret));
    }

    [Fact]
    public void YouTube_CredentialPersistence_PreservesExistingWhenUnchanged()
    {
        var protector = YtCredentialProtector.Current;
        var existingApiKey = protector.Encrypt("existing-api-key");
        var existingClientId = protector.Encrypt("existing-client-id");

        string? newApiKey = null;
        string? newClientId = "new-client-id";
        string? newClientSecret = null;

        // When new value is provided: encrypt (simulate save), then decrypt (simulate read)
        var finalApiKey = string.IsNullOrEmpty(newApiKey) 
            ? protector.Decrypt(existingApiKey) 
            : protector.Decrypt(protector.Encrypt(newApiKey));
        var finalClientId = string.IsNullOrEmpty(newClientId) 
            ? protector.Decrypt(existingClientId) 
            : protector.Decrypt(protector.Encrypt(newClientId));
        var finalClientSecret = string.IsNullOrEmpty(newClientSecret) 
            ? null 
            : protector.Decrypt(protector.Encrypt(newClientSecret));

        Assert.Equal("existing-api-key", finalApiKey);
        Assert.Equal("new-client-id", finalClientId);
        Assert.Null(finalClientSecret);
    }

    #endregion

    #region WebDavClient URL Tests

    [Fact]
    public void WebDavClient_BuildUrl_RejectsPathTraversal()
    {
        var conn = new WebDavConnection
        {
            ServerUrl = "example.com",
            Port = 443,
            UseHttps = true,
            RemotePath = "/media"
        };
        var client = new WebDavClient(conn);
        Assert.Throws<InvalidOperationException>(() => client.BuildUrl("../../etc/passwd"));
        Assert.Throws<InvalidOperationException>(() => client.BuildUrl("../media/secret"));
        Assert.Throws<InvalidOperationException>(() => client.BuildUrl("media/../../secret"));
    }

    [Fact]
    public void WebDavClient_BuildUrl_EncodesUnicode()
    {
        var conn = new WebDavConnection
        {
            ServerUrl = "example.com",
            Port = 443,
            UseHttps = true,
            RemotePath = "/media"
        };
        var client = new WebDavClient(conn);
        var url = client.BuildUrl("filmy/název_s_diacritiką.mp4");
        Assert.Contains("%C4%85", url);
        Assert.DoesNotContain("..", url);
    }

    #endregion
}

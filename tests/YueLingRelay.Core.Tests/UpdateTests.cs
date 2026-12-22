using YueLingRelay.Core;

public sealed class UpdateTests
{
    [Theory]
    [InlineData("http://mirror.example/")]
    [InlineData("https://user:pass@mirror.example/")]
    [InlineData("https://mirror.example/?x")]
    [InlineData("https://mirror.example/#x")]
    [InlineData("https://localhost/")]
    [InlineData("https://127.0.0.1/")]
    [InlineData("https://2130706433/")]
    [InlineData("https://[::ffff:127.0.0.1]/")]
    [InlineData("https://[fc00::1]/")]
    [InlineData("https://169.254.169.254/")]
    [InlineData("https://10.0.0.2/")]
    [InlineData("https://192.168.1.10/")]
    [InlineData("https://100.64.1.2/")]
    [InlineData("https://203.0.113.4/")]
    public void RejectsUnsafePrefix(string prefix) =>
        Assert.Throws<ArgumentException>(() => new UpdatePreferences(CustomMirrorPrefix: prefix).Validate());

    [Fact]
    public void SafeDefaultsAndStrictEnums()
    {
        var settings = RelaySettings.Default;
        Assert.False(settings.HasIpPurityApiKey);
        Assert.Equal(new UpdatePreferences(UpdateRouteMode.ProxyFirst, UpdateMirrorPreset.GhFast, null, false),
            settings.UpdatePreferences);
        new UpdatePreferences(UpdateRouteMode.Mirror, UpdateMirrorPreset.Custom, "https://mirror.example/path").Validate();
        Assert.Throws<ArgumentException>(() => new UpdatePreferences((UpdateRouteMode)42).Validate());
        Assert.Throws<ArgumentException>(() => new UpdatePreferences(MirrorPreset: (UpdateMirrorPreset)42).Validate());
        Assert.Throws<ArgumentException>(() => new UpdatePreferences(MirrorPreset: UpdateMirrorPreset.Custom).Validate());
        Assert.Throws<ArgumentException>(() => new UpdatePreferences(CustomMirrorPrefix: "https://mirror.example/" + new string('a', 120)).Validate());
        Assert.Throws<ArgumentException>(() => new Profile(Profile.PurityCredentialId, "bad", ProxyProtocol.Http,
            "127.0.0.1", 1234, "").Validate());
    }
}

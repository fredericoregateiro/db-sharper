using DbSharper.Core.Models;
using DbSharper.Core.Ssh;
using DbSharper.Core.Storage;
using DbSharper.Core.Transfer;
using Xunit;

namespace DbSharper.Tests;

public sealed class SshTunnelTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"dbsharper_ssh_{Guid.NewGuid():N}");

    public SshTunnelTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    [Fact]
    public void ConnectionProfile_CloneAndWithEndpoint_HandleSshTunnelCorrectly()
    {
        var profile = new ConnectionProfile
        {
            Name = "Prod via Bastion",
            Engine = DatabaseEngine.PostgreSql,
            Host = "db.internal",
            Port = 5432,
            Database = "app",
            Username = "readonly",
            SshTunnel = new SshTunnelConfig
            {
                Enabled = true,
                Host = "bastion.example.com",
                Port = 2222,
                Username = "deploy",
                AuthMethod = SshAuthMethod.PrivateKey,
                PrivateKeyPath = "~/.ssh/id_ed25519",
                HostKeyPolicy = SshHostKeyPolicy.Strict
            }
        };

        Assert.True(profile.UsesSshTunnel);

        var clone = profile.Clone();
        Assert.NotSame(profile.SshTunnel, clone.SshTunnel);
        clone.SshTunnel!.Host = "other.example.com";
        Assert.Equal("bastion.example.com", profile.SshTunnel!.Host);

        var tunneled = profile.WithEndpoint("127.0.0.1", 55432);
        Assert.Equal("127.0.0.1", tunneled.Host);
        Assert.Equal(55432, tunneled.Port);
        Assert.Null(tunneled.SshTunnel);
        Assert.False(tunneled.UsesSshTunnel);

        var sqliteProfile = new ConnectionProfile
        {
            Engine = DatabaseEngine.Sqlite,
            FilePath = "demo.sqlite",
            SshTunnel = new SshTunnelConfig { Enabled = true, Host = "bastion.example.com" }
        };
        Assert.False(sqliteProfile.UsesSshTunnel);
        Assert.False(sqliteProfile.RequiresPasswordPromptOnConnect);
    }

    [Fact]
    public void ConnectionProfile_RequiresPasswordPromptOnConnect_FollowsTruthTable()
    {
        var baseProfile = () => new ConnectionProfile
        {
            Engine = DatabaseEngine.MySql,
            Host = "127.0.0.1",
            Port = 3306
        };

        Assert.False(baseProfile().RequiresPasswordPromptOnConnect);

        var dbPrompt = baseProfile();
        dbPrompt.PromptForPassword = true;
        Assert.True(dbPrompt.RequiresPasswordPromptOnConnect);

        var sshAgentPrompt = baseProfile();
        sshAgentPrompt.SshTunnel = new SshTunnelConfig
        {
            Enabled = true,
            AuthMethod = SshAuthMethod.AgentOrConfig,
            PromptForSecret = true
        };
        Assert.False(sshAgentPrompt.RequiresPasswordPromptOnConnect);

        var sshPasswordPrompt = baseProfile();
        sshPasswordPrompt.SshTunnel = new SshTunnelConfig
        {
            Enabled = true,
            AuthMethod = SshAuthMethod.Password,
            PromptForSecret = true
        };
        Assert.True(sshPasswordPrompt.RequiresPasswordPromptOnConnect);

        var sshKeyPrompt = baseProfile();
        sshKeyPrompt.SshTunnel = new SshTunnelConfig
        {
            Enabled = true,
            AuthMethod = SshAuthMethod.PrivateKey,
            PromptForSecret = true
        };
        Assert.True(sshKeyPrompt.RequiresPasswordPromptOnConnect);

        var sshDisabled = baseProfile();
        sshDisabled.SshTunnel = new SshTunnelConfig
        {
            Enabled = false,
            AuthMethod = SshAuthMethod.Password,
            PromptForSecret = true
        };
        Assert.False(sshDisabled.RequiresPasswordPromptOnConnect);
    }

    [Fact]
    public void AppStorageService_RoundTripsSshSecretsAndLoadsLegacyJson()
    {
        var storage = new AppStorageService(_tempDir);
        var profile = new ConnectionProfile
        {
            Name = "SSH PG",
            Engine = DatabaseEngine.PostgreSql,
            Host = "10.0.0.5",
            Port = 5432,
            Database = "prod",
            Username = "app",
            SshTunnel = new SshTunnelConfig
            {
                Enabled = true,
                Host = "bastion.corp.local",
                Port = 2200,
                Username = "ops",
                AuthMethod = SshAuthMethod.PrivateKey,
                PrivateKeyPath = "~/.ssh/id_ed25519",
                HostKeyPolicy = SshHostKeyPolicy.AcceptNew
            }
        };

        storage.SetEncryptedPassword(profile, "db-secret-123");
        storage.SetEncryptedSshSecrets(profile, "ssh-pw-456", "key-pass-789");
        Assert.NotEqual("ssh-pw-456", profile.SshTunnel.EncryptedPassword);
        Assert.NotEqual("key-pass-789", profile.SshTunnel.EncryptedPassphrase);

        storage.SaveConnections([profile]);
        var loaded = Assert.Single(storage.LoadConnections());
        Assert.NotNull(loaded.SshTunnel);
        Assert.True(loaded.SshTunnel!.Enabled);
        Assert.Equal("bastion.corp.local", loaded.SshTunnel.Host);
        Assert.Equal(2200, loaded.SshTunnel.Port);
        Assert.Equal("ops", loaded.SshTunnel.Username);
        Assert.Equal(SshAuthMethod.PrivateKey, loaded.SshTunnel.AuthMethod);

        var secrets = storage.DecryptSecrets(loaded, "/custom/ssh");
        Assert.Equal("db-secret-123", secrets.DatabasePassword);
        Assert.Equal("ssh-pw-456", secrets.SshPassword);
        Assert.Equal("key-pass-789", secrets.SshPassphrase);
        Assert.Equal("/custom/ssh", secrets.SshExecutablePath);

        // Legacy connections.json without sshTunnel property
        File.WriteAllText(
            Path.Combine(_tempDir, "connections.json"),
            """
            [
              {
                "id": "legacy1",
                "name": "Legacy PG",
                "engine": "PostgreSql",
                "environment": "Development",
                "accessMode": "ReadWriteSafe",
                "host": "localhost",
                "port": 5432,
                "database": "postgres",
                "username": "postgres"
              }
            ]
            """);

        var legacy = Assert.Single(storage.LoadConnections());
        Assert.Equal("Legacy PG", legacy.Name);
        Assert.Null(legacy.SshTunnel);
        Assert.False(legacy.UsesSshTunnel);
    }

    [Fact]
    public void CliToolLocator_DetectsCustomSshPathAndNormalizesConfig()
    {
        var fakeSsh = Path.Combine(_tempDir, OperatingSystem.IsWindows() ? "ssh.exe" : "ssh");
        File.WriteAllText(fakeSsh, string.Empty);

        var cfg = new CliToolsConfig { SshPath = $"  {fakeSsh}  " };
        cfg.Normalize();
        Assert.Equal(fakeSsh, cfg.SshPath);
        Assert.Equal(fakeSsh, cfg.Clone().SshPath);

        var status = CliToolLocator.DetectTool(CliToolLocator.SshKey, cfg);
        Assert.True(status.IsAvailable);
        Assert.True(status.IsCustomPath);
        Assert.Equal(fakeSsh, status.ResolvedPath);
    }

    [Fact]
    public void SshTunnelManager_ExpandTildePath_ExpandsUserProfile()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Assert.Equal(home, SshTunnelManager.ExpandTildePath("~"));
        Assert.Equal(Path.Combine(home, ".ssh", "id_ed25519"), SshTunnelManager.ExpandTildePath("~/.ssh/id_ed25519"));
        Assert.Equal(Path.Combine(home, ".ssh", "id_rsa"), SshTunnelManager.ExpandTildePath(@"~\.ssh\id_rsa"));
        Assert.Equal(@"C:\keys\prod.pem", SshTunnelManager.ExpandTildePath(@"C:\keys\prod.pem"));
    }

    [Fact]
    public void SshTunnelManager_ValidateConfig_ChecksRequiredFieldsAndKeyFile()
    {
        var profile = new ConnectionProfile { Engine = DatabaseEngine.PostgreSql, Host = "127.0.0.1", Port = 5432 };

        Assert.Throws<InvalidOperationException>(() =>
            SshTunnelManager.ValidateConfig(profile, new SshTunnelConfig { Enabled = true, Host = "" }));

        Assert.Throws<InvalidOperationException>(() =>
            SshTunnelManager.ValidateConfig(profile, new SshTunnelConfig { Enabled = true, Host = "bastion", Port = 70000 }));

        Assert.Throws<InvalidOperationException>(() =>
            SshTunnelManager.ValidateConfig(profile, new SshTunnelConfig
            {
                Enabled = true,
                Host = "bastion",
                AuthMethod = SshAuthMethod.Password,
                Username = ""
            }));

        Assert.Throws<InvalidOperationException>(() =>
            SshTunnelManager.ValidateConfig(profile, new SshTunnelConfig
            {
                Enabled = true,
                Host = "bastion",
                AuthMethod = SshAuthMethod.PrivateKey,
                Username = ""
            }));

        // AgentOrConfig allows empty username so ~/.ssh/config can supply User.
        SshTunnelManager.ValidateConfig(profile, new SshTunnelConfig
        {
            Enabled = true,
            Host = "my-alias",
            Port = 0,
            AuthMethod = SshAuthMethod.AgentOrConfig,
            Username = ""
        });

        Assert.Throws<FileNotFoundException>(() =>
            SshTunnelManager.ValidateConfig(profile, new SshTunnelConfig
            {
                Enabled = true,
                Host = "bastion",
                Username = "deploy",
                AuthMethod = SshAuthMethod.PrivateKey,
                PrivateKeyPath = Path.Combine(_tempDir, "does-not-exist.key")
            }));

        var keyPath = Path.Combine(_tempDir, "id_ed25519");
        File.WriteAllText(keyPath, "dummy");
        SshTunnelManager.ValidateConfig(profile, new SshTunnelConfig
        {
            Enabled = true,
            Host = "bastion",
            Username = "deploy",
            AuthMethod = SshAuthMethod.PrivateKey,
            PrivateKeyPath = keyPath
        });
    }

    [Fact]
    public void SshTunnelManager_BuildSshStartInfo_BuildsCorrectArgsWithoutLeakingSecrets()
    {
        var pgProfile = new ConnectionProfile
        {
            Engine = DatabaseEngine.PostgreSql,
            Host = "::1",
            Port = 5432
        };

        // AgentOrConfig
        var agentConfig = new SshTunnelConfig
        {
            Enabled = true,
            Host = "prod-alias",
            Port = 0,
            AuthMethod = SshAuthMethod.AgentOrConfig,
            HostKeyPolicy = SshHostKeyPolicy.AcceptNew
        };
        var agentPsi = SshTunnelManager.BuildSshStartInfo("ssh", pgProfile, agentConfig, 55001);
        Assert.Contains("BatchMode=yes", agentPsi.ArgumentList);
        Assert.Contains("StrictHostKeyChecking=accept-new", agentPsi.ArgumentList);
        Assert.Contains("127.0.0.1:55001:[::1]:5432", agentPsi.ArgumentList);
        Assert.DoesNotContain("-p", agentPsi.ArgumentList);
        Assert.DoesNotContain("-l", agentPsi.ArgumentList);
        Assert.Equal("--", agentPsi.ArgumentList[^2]);
        Assert.Equal("prod-alias", agentPsi.ArgumentList[^1]);

        // PrivateKey WITHOUT askpass -> includes BatchMode=yes
        var keyPath = Path.Combine(_tempDir, "test.key");
        File.WriteAllText(keyPath, "dummy");
        var keyConfig = new SshTunnelConfig
        {
            Enabled = true,
            Host = "bastion.example.com",
            Port = 2222,
            Username = "ops",
            AuthMethod = SshAuthMethod.PrivateKey,
            PrivateKeyPath = keyPath,
            HostKeyPolicy = SshHostKeyPolicy.Strict
        };
        var keyNoAskPsi = SshTunnelManager.BuildSshStartInfo("ssh", pgProfile, keyConfig, 55002);
        Assert.Contains("IdentitiesOnly=yes", keyNoAskPsi.ArgumentList);
        Assert.Contains("BatchMode=yes", keyNoAskPsi.ArgumentList);
        Assert.Contains("StrictHostKeyChecking=yes", keyNoAskPsi.ArgumentList);
        Assert.Contains("-i", keyNoAskPsi.ArgumentList);
        Assert.Contains(keyPath, keyNoAskPsi.ArgumentList);
        Assert.Contains("2222", keyNoAskPsi.ArgumentList);
        Assert.Contains("ops", keyNoAskPsi.ArgumentList);

        // PrivateKey WITH askpass -> must NOT include BatchMode=yes
        var askEnv = new Dictionary<string, string>
        {
            ["SSH_ASKPASS"] = "/app/dbsharper",
            ["SSH_ASKPASS_REQUIRE"] = "force"
        };
        var keyAskPsi = SshTunnelManager.BuildSshStartInfo("ssh", pgProfile, keyConfig, 55003, askEnv);
        Assert.DoesNotContain("BatchMode=yes", keyAskPsi.ArgumentList);
        Assert.Equal("force", keyAskPsi.Environment["SSH_ASKPASS_REQUIRE"]);

        // Password auth -> must NOT contain BatchMode=yes or secret in arguments
        const string secret = "Ultra$ecretSshPw!";
        var pwConfig = new SshTunnelConfig
        {
            Enabled = true,
            Host = "bastion.example.com",
            Port = 22,
            Username = "ubuntu",
            AuthMethod = SshAuthMethod.Password,
            HostKeyPolicy = SshHostKeyPolicy.Disabled
        };
        var pwPsi = SshTunnelManager.BuildSshStartInfo("ssh", pgProfile, pwConfig, 55004, askEnv);
        Assert.DoesNotContain("BatchMode=yes", pwPsi.ArgumentList);
        Assert.Contains("PreferredAuthentications=password,keyboard-interactive", pwPsi.ArgumentList);
        Assert.Contains("PubkeyAuthentication=no", pwPsi.ArgumentList);
        Assert.Contains("StrictHostKeyChecking=no", pwPsi.ArgumentList);
        Assert.DoesNotContain(pwPsi.ArgumentList, a => a.Contains(secret, StringComparison.Ordinal));
    }

    [Fact]
    public void SshTunnelManager_ExtractUserFriendlyError_StripsDebugNoise()
    {
        var lines = new[]
        {
            "OpenSSH_9.5p2, LibreSSL 3.8.2",
            "debug1: Reading configuration data /etc/ssh/ssh_config",
            "debug2: resolving \"bastion.example.com\" port 22",
            "debug3: send packet: type 50",
            "Permission denied (publickey,password)."
        };

        var err = SshTunnelManager.ExtractUserFriendlyError(lines, 255);
        Assert.Equal("Permission denied (publickey,password).", err);
        Assert.DoesNotContain("debug1:", err);
        Assert.DoesNotContain("OpenSSH_", err);
    }

    [Fact]
    public void ValidateCopyCompatibility_DistinguishesDirectAndSshBastions()
    {
        var direct = new ConnectionProfile
        {
            Name = "Local PG",
            Engine = DatabaseEngine.PostgreSql,
            Host = "localhost",
            Port = 5432,
            AccessMode = AccessMode.ReadWriteSafe
        };

        var bastionA = new ConnectionProfile
        {
            Name = "Remote PG A",
            Engine = DatabaseEngine.PostgreSql,
            Host = "localhost",
            Port = 5432,
            AccessMode = AccessMode.ReadWriteSafe,
            SshTunnel = new SshTunnelConfig { Enabled = true, Host = "bastion-a.example.com", Port = 22 }
        };

        var bastionB = new ConnectionProfile
        {
            Name = "Remote PG B",
            Engine = DatabaseEngine.PostgreSql,
            Host = "localhost",
            Port = 5432,
            AccessMode = AccessMode.ReadWriteSafe,
            SshTunnel = new SshTunnelConfig { Enabled = true, Host = "bastion-b.example.com", Port = 22 }
        };

        var bastionADup = bastionA.Clone();

        Assert.True(DatabaseTransferService.ValidateCopyCompatibility(bastionA, "app", direct, "app").IsValid);
        Assert.True(DatabaseTransferService.ValidateCopyCompatibility(bastionA, "app", bastionB, "app").IsValid);
        Assert.False(DatabaseTransferService.ValidateCopyCompatibility(bastionA, "app", bastionADup, "app").IsValid);
        Assert.True(DatabaseTransferService.ValidateCopyCompatibility(bastionA, "app", bastionADup, "app_copy").IsValid);
    }
}

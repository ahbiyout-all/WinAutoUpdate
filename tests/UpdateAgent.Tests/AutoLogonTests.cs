using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using UpdateAgent.Core.Storage;
using UpdateAgent.Core.Windows.AutoLogon;
using UpdateAgent.LabManager.Services;
using UpdateAgent.LabManager.Storage;
using UpdateAgent.Service.Commands;
using UpdateAgent.Service.Configuration;
using UpdateAgent.Shared.Compatibility;
using UpdateAgent.Shared.Models;
using UpdateAgent.Shared.Serialization;

namespace UpdateAgent.Tests;

/// <summary>Windows 자동 로그온 구성/해제와 서버의 민감 payload 보관 규칙.</summary>
public sealed class AutoLogonTests
{
    private const string TestSecret = "P@ssw0rd!";

    [Fact]
    public void Normalize_AcceptsLocalAccountForms()
    {
        Assert.True(AutoLogonService.TryNormalizeUserName(
            "student", null, "PC-01", out var user, out var domain, out var error), error);
        Assert.Equal("student", user);
        Assert.Equal("PC-01", domain);

        Assert.True(AutoLogonService.TryNormalizeUserName(
            @".\student", null, "PC-01", out user, out domain, out error), error);
        Assert.Equal("student", user);
        Assert.Equal("PC-01", domain);

        Assert.True(AutoLogonService.TryNormalizeUserName(
            @"PC-01\student", "pc-01", "PC-01", out user, out domain, out error), error);
        Assert.Equal("student", user);
        Assert.Equal("PC-01", domain);
    }

    [Theory]
    [InlineData("student@example.com", null)]
    [InlineData("student", "DOMAIN")]
    [InlineData("PC-02\\student", "PC-01")]
    [InlineData("bad\\name\\more", null)]
    public void Normalize_RejectsNonLocalAccounts(string userName, string? domain)
    {
        Assert.False(AutoLogonService.TryNormalizeUserName(
            userName, domain, "PC-01", out _, out _, out _));
    }

    [Theory]
    [InlineData("student", null, "PC-01", true)]
    [InlineData(@"PC-01\student", null, "PC-01", true)]
    [InlineData(@".\student", null, "PC-01", true)]
    [InlineData("STUDENT", "pc-01", "PC-01", true)]
    [InlineData("other", null, "PC-01", false)]
    [InlineData("student", "OTHER", "PC-01", false)]
    [InlineData("student@example.com", null, "PC-01", false)]
    [InlineData(@"PC-02\student", null, "PC-01", false)]
    public void AccountMatchesConfigured_ComparesLocalAccount(
        string userName, string? domain, string machineName, bool expected)
    {
        var info = new AutoLogonInfo
        {
            Configured = true,
            Enabled = true,
            UserName = "student",
            Domain = "PC-01",
            HasStoredCredential = true,
        };

        Assert.Equal(
            expected,
            AutoLogonAccount.MatchesConfigured(info, userName, domain, machineName));
    }

    [Fact]
    public void AccountMatchesConfigured_RequiresConfiguredStatus()
    {
        var info = new AutoLogonInfo { UserName = "student", Domain = "PC-01" };

        Assert.False(AutoLogonAccount.MatchesConfigured(info, "student", null, "PC-01"));
        Assert.False(AutoLogonAccount.MatchesConfigured(null, "student", null, "PC-01"));
    }

    [Fact]
    public void RequestPolicy_SkipsPasswordOnlyForMatchingConfiguredAccount()
    {
        var info = new AutoLogonInfo
        {
            Configured = true,
            Enabled = true,
            UserName = "student",
            Domain = "PC-01",
            HasStoredCredential = true,
        };

        Assert.Null(AutoLogonRequestPolicy.GetPasswordError(
            "", skipIfConfigured: true, info, "student", null, "PC-01"));
        Assert.Null(AutoLogonRequestPolicy.GetPasswordError(
            TestSecret, skipIfConfigured: false, info, "student", null, "PC-01"));

        Assert.NotNull(AutoLogonRequestPolicy.GetPasswordError(
            "", skipIfConfigured: false, info, "student", null, "PC-01"));
        Assert.NotNull(AutoLogonRequestPolicy.GetPasswordError(
            "", skipIfConfigured: true, current: null, "student", null, "PC-01"));
        Assert.NotNull(AutoLogonRequestPolicy.GetPasswordError(
            "", skipIfConfigured: true, info, "other", null, "PC-01"));
        Assert.NotNull(AutoLogonRequestPolicy.GetPasswordError(
            "", skipIfConfigured: true, info, "student", "OTHER", "PC-01"));
    }

    [Fact]
    public void Configure_AppliesRegistryAndStoresSecret()
    {
        var platform = new FakePlatform();
        var service = new AutoLogonService(platform);

        var result = service.Configure("student", null, TestSecret);

        Assert.True(result.Success, result.Message);
        Assert.Equal("student", platform.AppliedUser);
        Assert.Equal("PC-01", platform.AppliedDomain);
        Assert.Equal(TestSecret, platform.StoredPassword);
        Assert.NotNull(platform.Record);

        var status = service.GetStatus();
        Assert.True(status.Configured);
        Assert.True(status.Enabled);
        Assert.Equal("student", status.UserName);
        Assert.Equal("PC-01", status.Domain);
        Assert.True(status.HasStoredCredential);
        Assert.False(status.PlaintextPasswordPresent);
    }

    [Fact]
    public void Configure_RollsBackWhenSecretStoreFails()
    {
        var platform = new FakePlatform { ThrowOnStorePassword = true };
        var service = new AutoLogonService(platform);

        var result = service.Configure("student", null, TestSecret);

        Assert.False(result.Success);
        Assert.Contains("설정하지 못했습니다", result.Message);
        Assert.Contains("write-record", platform.Calls);
        Assert.Contains("clear-registry", platform.Calls);
        Assert.Contains("delete-record", platform.Calls);
        Assert.Null(platform.Record);
        Assert.Null(platform.StoredPassword);
        Assert.False(platform.Registry.AutoAdminLogon);
    }

    [Fact]
    public void Clear_RemovesRegistrySecretAndRecord()
    {
        var platform = new FakePlatform();
        var service = new AutoLogonService(platform);
        Assert.True(service.Configure("student", null, TestSecret).Success);

        var result = service.Clear();

        Assert.True(result.Success, result.Message);
        Assert.False(platform.Registry.AutoAdminLogon);
        Assert.Null(platform.StoredPassword);
        Assert.Null(platform.Record);
        Assert.False(service.GetStatus().Configured);
    }

    [Fact]
    public void Status_ReportsLeftoverPlaintextPassword()
    {
        var platform = new FakePlatform
        {
            Registry = new AutoLogonRegistryState(
                AutoAdminLogon: true,
                UserName: "student",
                Domain: "PC-01",
                HasPlaintextPassword: true),
            Record = """
                {"version":1,"userName":"student","domain":"PC-01","password":"x",
                 "updatedAt":"2026-01-01T00:00:00+00:00"}
                """,
        };
        var service = new AutoLogonService(platform);

        var status = service.GetStatus();

        Assert.True(status.Configured);
        Assert.True(status.PlaintextPasswordPresent);
        Assert.NotNull(status.UpdatedAt);
    }

    [Fact]
    public void Status_DoesNotReportConfiguredForCorruptRecord()
    {
        var platform = new FakePlatform
        {
            Registry = new AutoLogonRegistryState(
                AutoAdminLogon: true,
                UserName: "student",
                Domain: "PC-01",
                HasPlaintextPassword: false),
            Record = "{not-valid-json",
        };
        var service = new AutoLogonService(platform);

        var status = service.GetStatus();

        Assert.True(status.Enabled);
        Assert.False(status.HasStoredCredential);
        Assert.False(status.Configured);
    }

    [Fact]
    public void CommandCapabilities_GateAutoLogonCommands()
    {
        Assert.Contains(CommandType.ConfigureAutoLogon, CommandCapabilities.Gated);
        Assert.Contains(CommandType.ClearAutoLogon, CommandCapabilities.Gated);

        var legacy = new AgentInfo { AgentId = "pc-1" };
        Assert.False(CommandCapabilities.Supports(legacy, CommandType.ConfigureAutoLogon));

        var current = new AgentInfo
        {
            AgentId = "pc-1",
            SupportedCommandTypes = [CommandType.ConfigureAutoLogon, CommandType.ClearAutoLogon],
        };
        Assert.True(CommandCapabilities.Supports(current, CommandType.ConfigureAutoLogon));
        Assert.True(CommandCapabilities.Supports(current, CommandType.ClearAutoLogon));
    }

    [Fact]
    public async Task CommandExecutor_ConfiguresAndClearsAutoLogon()
    {
        var root = NewTempDirectory();
        try
        {
            var store = new SqliteJobStore(Path.Combine(root, "agent.db"));
            await store.InitializeAsync();
            var platform = new FakePlatform();
            var executor = new CommandExecutor(
                null!,
                null!,
                null!,
                store,
                new ServerPolicyProvider(store),
                NullLogger<CommandExecutor>.Instance,
                autoLogon: new AutoLogonService(platform));

            var configurePayload = UpdateAgentJson.Serialize(new AutoLogonCommandPayload
            {
                UserName = "student",
                Domain = null,
                Password = TestSecret,
            });
            await executor.ExecuteAsync(
            [
                new AgentCommand
                {
                    CommandId = "cmd-auto-configure",
                    AgentId = "pc-1",
                    Type = CommandType.ConfigureAutoLogon,
                    PayloadJson = configurePayload,
                },
            ]);

            var configured = Assert.Single(executor.SnapshotResults());
            Assert.True(configured.Success, configured.Message);
            Assert.Equal("student", platform.AppliedUser);
            Assert.Equal(TestSecret, platform.StoredPassword);
            Assert.DoesNotContain(TestSecret, configured.Message);

            await executor.ExecuteAsync(
            [
                new AgentCommand
                {
                    CommandId = "cmd-auto-clear",
                    AgentId = "pc-1",
                    Type = CommandType.ClearAutoLogon,
                },
            ]);

            Assert.Equal(2, executor.SnapshotResults().Count);
            Assert.Null(platform.StoredPassword);
            Assert.False(platform.Registry.AutoAdminLogon);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            TryDelete(root);
        }
    }

    [Fact]
    public void CommandSecretProtector_RoundTripsAndHidesPlaintext()
    {
        var protectedText = CommandSecretProtector.Protect(TestSecret);

        Assert.DoesNotContain(TestSecret, protectedText);
        Assert.Equal(TestSecret, CommandSecretProtector.TryUnprotect(protectedText));
        Assert.Null(CommandSecretProtector.TryUnprotect("not-base64!!"));
    }

    [Fact]
    public async Task LabStore_DeliversSecretPayloadAndPurgesAfterAck()
    {
        await WithStoreAsync(async (store, databasePath) =>
        {
            var payload = UpdateAgentJson.Serialize(new AutoLogonCommandPayload
            {
                UserName = "student",
                Domain = "PC-01",
                Password = TestSecret,
            });
            var command = new AgentCommand
            {
                CommandId = "cmd-secret",
                AgentId = "Pc-1",
                Type = CommandType.ConfigureAutoLogon,
                PayloadJson = "{}",
            };
            await store.AddCommandWithAuditAsync(
                command,
                "teacher",
                "auto-logon-configure",
                "PC-01",
                "자동 로그온 설정",
                secretPayload: payload);

            // 명령 테이블과 서버 DB 파일에는 평문 암호가 남지 않는다.
            var stored = await store.GetCommandAsync("cmd-secret");
            Assert.NotNull(stored);
            Assert.Equal("{}", stored!.PayloadJson);

            await using (var connection = new SqliteConnection($"Data Source={databasePath}"))
            {
                await connection.OpenAsync();
                await using var raw = connection.CreateCommand();
                raw.CommandText = "SELECT payload_json FROM commands WHERE command_id = 'cmd-secret';";
                Assert.Equal("{}", await raw.ExecuteScalarAsync());

                await using var secret = connection.CreateCommand();
                secret.CommandText = """
                    SELECT protected_payload FROM command_secrets WHERE command_id = 'cmd-secret';
                    """;
                var protectedText = Assert.IsType<string>(await secret.ExecuteScalarAsync());
                Assert.DoesNotContain(TestSecret, protectedText);
            }

            // 배달 직전에만 복호화되고, 결과 확정 전 재배달도 같은 payload를 쓴다.
            var delivered = await store.TakePendingCommandsAsync("pc-1", 10);
            Assert.Equal(payload, Assert.Single(delivered).PayloadJson);
            var redelivered = await store.TakePendingCommandsAsync("pc-1", 10);
            Assert.Equal(payload, Assert.Single(redelivered).PayloadJson);

            var accepted = await store.CompleteCommandResultsAsync("pc-1",
            [
                new CommandResult
                {
                    CommandId = "cmd-secret",
                    AgentId = "pc-1",
                    Success = true,
                    Message = "ok",
                },
            ]);
            Assert.Contains("cmd-secret", accepted);

            await using (var connection = new SqliteConnection($"Data Source={databasePath}"))
            {
                await connection.OpenAsync();
                await using var secret = connection.CreateCommand();
                secret.CommandText = """
                    SELECT COUNT(*) FROM command_secrets WHERE command_id = 'cmd-secret';
                    """;
                Assert.Equal(0L, await secret.ExecuteScalarAsync());
            }
        });
    }

    [Fact]
    public async Task LabStore_RejectsAutoLogonCommandWithoutSecret()
    {
        await WithStoreAsync(async (store, _) =>
        {
            await store.AddCommandAsync(new AgentCommand
            {
                CommandId = "cmd-no-secret",
                AgentId = "pc-1",
                Type = CommandType.ConfigureAutoLogon,
                PayloadJson = "{}",
            });

            var delivered = await store.TakePendingCommandsAsync("pc-1", 10);

            Assert.Empty(delivered);
            var stored = await store.GetCommandAsync("cmd-no-secret");
            Assert.NotNull(stored);
            Assert.Equal(CommandStatus.Rejected, stored!.Status);
            Assert.Contains("복호화", stored.ResultMessage ?? "");
        });
    }

    private static async Task WithStoreAsync(Func<LabStore, string, Task> action)
    {
        var root = NewTempDirectory();
        var databasePath = Path.Combine(root, "lab.db");
        try
        {
            var store = new LabStore(databasePath);
            await store.InitializeAsync();
            await action(store, databasePath);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            TryDelete(root);
        }
    }

    private static string NewTempDirectory()
    {
        var path = Path.Combine(
            Path.GetTempPath(), "UpdateAgentAutoLogon", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void TryDelete(string path)
    {
        try { Directory.Delete(path, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private sealed class FakePlatform : IAutoLogonPlatform
    {
        public string MachineName { get; set; } = "PC-01";
        public AutoLogonRegistryState Registry { get; set; } = AutoLogonRegistryState.Empty;
        public string? Record { get; set; }
        public string? StoredPassword { get; set; }
        public string? AppliedUser { get; private set; }
        public string? AppliedDomain { get; private set; }
        public bool ThrowOnStorePassword { get; set; }
        public List<string> Calls { get; } = [];

        public AutoLogonRegistryState ReadRegistry() => Registry;

        public void ApplyRegistry(string userName, string domain)
        {
            Calls.Add("apply-registry");
            AppliedUser = userName;
            AppliedDomain = domain;
            Registry = new AutoLogonRegistryState(true, userName, domain, false);
        }

        public void ClearRegistry()
        {
            Calls.Add("clear-registry");
            Registry = AutoLogonRegistryState.Empty;
        }

        public void StorePassword(string password)
        {
            Calls.Add("store-password");
            if (ThrowOnStorePassword) throw new InvalidOperationException("store failed");
            StoredPassword = password;
        }

        public void ClearPassword()
        {
            Calls.Add("clear-password");
            StoredPassword = null;
        }

        public string? ReadRecord() => Record;

        public void WriteRecord(string json)
        {
            Calls.Add("write-record");
            Record = json;
        }

        public void DeleteRecord()
        {
            Calls.Add("delete-record");
            Record = null;
        }
    }
}

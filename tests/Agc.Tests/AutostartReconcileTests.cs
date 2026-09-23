using Agc.Infrastructure;
using Xunit;

namespace Agc.Tests;

/// <summary>
/// 启动自愈：注册表自启项指向旧 exe 时（TFM / 输出目录变更后），启动必须纠偏到当前 exe。
/// 反向约束同样重要：停用自启时**不得**删除注册表项，用户手工添加的项不能被清掉。
/// </summary>
public class AutostartReconcileTests
{
    private const string Current = @"C:\new\bin\Agc.exe";
    private const string Stale = @"C:\old\bin\net8.0-windows\win-x64\Agc.exe";

    private sealed class FakeStore : IAutostartStore
    {
        public string? Value;
        public int Writes;
        public int Deletes;
        public bool ThrowOnWrite;
        public bool ThrowOnRead;

        public string? Read()
        {
            if (ThrowOnRead) throw new UnauthorizedAccessException("denied");
            return Value;
        }

        public void Write(string value)
        {
            if (ThrowOnWrite) throw new UnauthorizedAccessException("denied");
            Writes++;
            Value = value;
        }

        public void Delete()
        {
            Deletes++;
            Value = null;
        }
    }

    [Fact]
    public void Disabled_DoesNotTouchRegistry()
    {
        var store = new FakeStore { Value = $"\"{Stale}\"" };

        var result = Autostart.Reconcile(enabled: false, currentExePath: Current, store);

        Assert.Equal(AutostartReconcileResult.SkippedDisabled, result);
        Assert.Equal(0, store.Writes);
        Assert.Equal(0, store.Deletes);
        Assert.Equal($"\"{Stale}\"", store.Value);   // 原样保留，绝不删除
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void MissingOrBlankValue_WritesCurrentPath(string? registered)
    {
        var store = new FakeStore { Value = registered };

        var result = Autostart.Reconcile(enabled: true, currentExePath: Current, store);

        Assert.Equal(AutostartReconcileResult.Repointed, result);
        Assert.Equal($"\"{Current}\"", store.Value);
    }

    [Fact]
    public void SamePath_DifferingOnlyInCase_IsUnchanged()
    {
        var store = new FakeStore { Value = "\"c:\\NEW\\BIN\\agc.EXE\"" };

        var result = Autostart.Reconcile(enabled: true, currentExePath: Current, store);

        Assert.Equal(AutostartReconcileResult.Unchanged, result);
        Assert.Equal(0, store.Writes);
    }

    [Fact]
    public void SamePath_WithoutQuotesOrWithSurroundingSpace_IsUnchanged()
    {
        var store = new FakeStore { Value = $"  {Current}  " };

        var result = Autostart.Reconcile(enabled: true, currentExePath: Current, store);

        Assert.Equal(AutostartReconcileResult.Unchanged, result);
        Assert.Equal(0, store.Writes);
    }

    [Fact]
    public void DifferentPath_RepointsToCurrentExe()
    {
        var store = new FakeStore { Value = $"\"{Stale}\"" };

        var result = Autostart.Reconcile(enabled: true, currentExePath: Current, store);

        Assert.Equal(AutostartReconcileResult.Repointed, result);
        Assert.Equal($"\"{Current}\"", store.Value);
    }

    [Fact]
    public void WriteThrows_ReturnsFailedWithoutThrowing()
    {
        var store = new FakeStore { Value = $"\"{Stale}\"", ThrowOnWrite = true };

        var result = Autostart.Reconcile(enabled: true, currentExePath: Current, store);

        Assert.Equal(AutostartReconcileResult.Failed, result);
    }

    [Fact]
    public void ReadThrows_ReturnsFailedWithoutThrowing()
    {
        var store = new FakeStore { ThrowOnRead = true };

        var result = Autostart.Reconcile(enabled: true, currentExePath: Current, store);

        Assert.Equal(AutostartReconcileResult.Failed, result);
        Assert.Equal(0, store.Writes);
    }

    [Fact]
    public void BlankCurrentExePath_ReturnsFailedWithoutWriting()
    {
        var store = new FakeStore { Value = $"\"{Stale}\"" };

        var result = Autostart.Reconcile(enabled: true, currentExePath: "   ", store);

        Assert.Equal(AutostartReconcileResult.Failed, result);
        Assert.Equal(0, store.Writes);
        Assert.Equal($"\"{Stale}\"", store.Value);   // 宁可不改，也不写入空路径
    }
}

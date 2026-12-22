using System;
using ZodiacBuddy.Stages.Animus;

namespace ZodiacBuddy.Systems.Fates;

internal enum FateGrinderRsrRestoreResult
{
    Restored,
    NoBackup,
    Conflict,
    Failed,
}

internal static class FateGrinderRsrPresetManager
{
    internal const string DesiredHostileType = "AllTargetsCanAttack";
    internal const bool DesiredIgnoreNonFateInFate = true;
    internal const bool DesiredForlornPriority = true;

    internal static RotationSolverGrinderSettings DesiredSettings
        => new(DesiredHostileType, DesiredIgnoreNonFateInFate, DesiredForlornPriority);

    internal static bool TryReadCurrent(out RotationSolverGrinderSettings settings, out string error)
        => RSRIPC.TryReadGrinderSettings(out settings, out error);

    internal static bool AreDesiredSettingsActive(out string detail)
    {
        if (!TryReadCurrent(out var current, out var error))
        {
            detail = error;
            return false;
        }

        if (!Matches(current, DesiredSettings))
        {
            detail = $"当前设置　{Format(current)}。所需设置　{Format(DesiredSettings)}。";
            return false;
        }

        detail = "RSR 预设已就绪。";
        return true;
    }

    internal static bool TryApply(out string message)
    {
        var config = Service.Configuration.FateGrinder;
        var backup = config.RsrSettingsBackup;
        if (backup.IsValid)
        {
            if (!backup.HasForlornPrioritySnapshot)
                return TryUpgradeLegacyBackupAndApply(backup, out message);

            message = "已有 RSR 还原点，请先还原或丢弃后再应用。";
            return false;
        }

        if (!TryReadCurrent(out var original, out var readError))
        {
            message = $"无法读取当前 RSR 设置，未做更改。{readError}";
            return false;
        }

        var desired = DesiredSettings;
        if (Matches(original, desired))
        {
            message = "当前 RSR 设置已与 ZBR 预设一致。";
            return true;
        }

        backup.Capture(original, desired);
        Service.Configuration.Save();

        var writeError = string.Empty;
        var verifyError = string.Empty;
        RotationSolverGrinderSettings verified = default;
        if (!TryWrite(desired, includeForlornPriority: true, out writeError)
            || !TryReadCurrent(out verified, out verifyError)
            || !Matches(verified, desired))
        {
            var failure = !string.IsNullOrWhiteSpace(writeError)
                ? writeError
                : !string.IsNullOrWhiteSpace(verifyError)
                    ? verifyError
                    : "写入后 RSR 返回的设置与预期不符。";

            if (TryWrite(original, includeForlornPriority: true, out _)
                && TryReadCurrent(out var restored, out _)
                && Matches(restored, original))
            {
                backup.Clear();
                Service.Configuration.Save();
                message = $"预设应用失败，已还原原来的 RSR 设置。{failure}";
                return false;
            }

            Service.Configuration.Save();
            message = $"无法确认预设是否已应用或回滚。ZBR 仍保留原来的 RSR 设置。{failure}";
            return false;
        }

        Service.PluginLog.Verbose("[ZodiacBuddy/FATE-GRINDER-RSR] Preset applied; restore point saved.");
        message = "已应用 ZBR 的 RSR 预设，原设置已备份。";
        return true;
    }

    private static bool TryUpgradeLegacyBackupAndApply(FateGrinderRsrSettingsBackup backup, out string message)
    {
        if (!TryReadCurrent(out var current, out var readError))
        {
            message = $"无法升级现有 RSR 还原点，未做更改。{readError}";
            return false;
        }

        if (!MatchesLegacyApplied(current, backup))
        {
            message = "旧还原点未包含迷失者优先设置，且 RSR 设置已经更改。请先还原或丢弃旧还原点。";
            return false;
        }

        backup.OriginalForlornPriority = current.ForlornPriority;
        backup.AppliedForlornPriority = DesiredForlornPriority;
        backup.HasForlornPrioritySnapshot = true;
        Service.Configuration.Save();

        var desired = DesiredSettings;
        var writeError = string.Empty;
        var verifyError = string.Empty;
        RotationSolverGrinderSettings verified = default;
        if (!TryWrite(desired, includeForlornPriority: true, out writeError)
            || !TryReadCurrent(out verified, out verifyError)
            || !Matches(verified, desired))
        {
            var failure = !string.IsNullOrWhiteSpace(writeError)
                ? writeError
                : !string.IsNullOrWhiteSpace(verifyError)
                    ? verifyError
                    : "写入后 RSR 未返回升级后的预设。";
            message = $"无法升级当前 RSR 预设，已保留完整还原点。{failure}";
            return false;
        }

        Service.PluginLog.Verbose("[ZodiacBuddy/FATE-GRINDER-RSR] Legacy restore point upgraded for Forlorn priority.");
        message = "RSR 预设已升级，已开启迷失者优先并备份原设置。";
        return true;
    }

    internal static FateGrinderRsrRestoreResult TryRestore(bool force, out string message)
    {
        var backup = Service.Configuration.FateGrinder.RsrSettingsBackup;
        if (!backup.IsValid)
        {
            message = "没有已保存的 RSR 还原点。";
            return FateGrinderRsrRestoreResult.NoBackup;
        }

        var original = new RotationSolverGrinderSettings(
            backup.OriginalHostileType,
            backup.OriginalIgnoreNonFateInFate,
            backup.OriginalForlornPriority);
        var applied = new RotationSolverGrinderSettings(
            backup.AppliedHostileType,
            backup.AppliedIgnoreNonFateInFate,
            backup.AppliedForlornPriority);

        if (!force)
        {
            if (!TryReadCurrent(out var current, out var readError))
            {
                message = $"无法验证当前 RSR 设置，未做更改。{readError}";
                return FateGrinderRsrRestoreResult.Failed;
            }

            var matchesApplied = backup.HasForlornPrioritySnapshot
                ? Matches(current, applied)
                : MatchesLegacyApplied(current, backup);
            if (!matchesApplied)
            {
                message = backup.HasForlornPrioritySnapshot
                    ? $"应用 ZBR 预设后 RSR 设置发生了变化。当前设置　{Format(current)}。原设置　{Format(original)}。"
                    : $"应用旧版 ZBR 预设后 RSR 设置发生了变化。当前敌对目标为 {current.HostileType}，忽略非任务敌人为{OnOff(current.IgnoreNonFateInFate)}。";
                return FateGrinderRsrRestoreResult.Conflict;
            }
        }

        if (!TryWrite(original, backup.HasForlornPrioritySnapshot, out var writeError))
        {
            message = $"无法还原 RSR 设置，已保留还原点。{writeError}";
            return FateGrinderRsrRestoreResult.Failed;
        }

        if (!TryReadCurrent(out var verified, out var verifyError))
        {
            message = $"已请求还原 RSR 设置，但无法验证，已保留还原点。{verifyError}";
            return FateGrinderRsrRestoreResult.Failed;
        }

        var restored = backup.HasForlornPrioritySnapshot
            ? Matches(verified, original)
            : MatchesLegacyOriginal(verified, backup);
        if (!restored)
        {
            message = $"RSR 还原验证失败，已保留还原点。当前设置　{Format(verified)}。";
            return FateGrinderRsrRestoreResult.Failed;
        }

        backup.Clear();
        Service.Configuration.Save();
        Service.PluginLog.Verbose($"[ZodiacBuddy/FATE-GRINDER-RSR] Saved settings restored; forced={force}.");
        message = "已还原原来的 RSR 设置。";
        return FateGrinderRsrRestoreResult.Restored;
    }

    internal static void KeepCurrentAndClearBackup()
    {
        var backup = Service.Configuration.FateGrinder.RsrSettingsBackup;
        if (!backup.IsValid)
            return;

        backup.Clear();
        Service.Configuration.Save();
        Service.PluginLog.Verbose("[ZodiacBuddy/FATE-GRINDER-RSR] Restore point cleared; current settings kept.");
    }

    private static bool TryWrite(RotationSolverGrinderSettings settings, bool includeForlornPriority, out string error)
    {
        error = string.Empty;
        if (!RSRIPC.TrySetSetting("HostileType", settings.HostileType))
        {
            error = $"无法将 RSR 的 HostileType 设为 {settings.HostileType}。";
            return false;
        }

        if (!RSRIPC.TrySetSetting("IgnoreNonFateInFate", settings.IgnoreNonFateInFate.ToString()))
        {
            error = $"无法将 RSR 的 IgnoreNonFateInFate 设为 {settings.IgnoreNonFateInFate}。";
            return false;
        }

        if (includeForlornPriority
            && !RSRIPC.TrySetSetting("ForlornPriority", settings.ForlornPriority.ToString()))
        {
            error = $"无法将 RSR 的 ForlornPriority 设为 {settings.ForlornPriority}。";
            return false;
        }

        return true;
    }

    private static bool Matches(RotationSolverGrinderSettings left, RotationSolverGrinderSettings right)
        => string.Equals(left.HostileType, right.HostileType, StringComparison.OrdinalIgnoreCase)
            && left.IgnoreNonFateInFate == right.IgnoreNonFateInFate
            && left.ForlornPriority == right.ForlornPriority;

    private static bool MatchesLegacyApplied(RotationSolverGrinderSettings current, FateGrinderRsrSettingsBackup backup)
        => string.Equals(current.HostileType, backup.AppliedHostileType, StringComparison.OrdinalIgnoreCase)
            && current.IgnoreNonFateInFate == backup.AppliedIgnoreNonFateInFate;

    private static bool MatchesLegacyOriginal(RotationSolverGrinderSettings current, FateGrinderRsrSettingsBackup backup)
        => string.Equals(current.HostileType, backup.OriginalHostileType, StringComparison.OrdinalIgnoreCase)
            && current.IgnoreNonFateInFate == backup.OriginalIgnoreNonFateInFate;

    internal static string Format(RotationSolverGrinderSettings settings)
        => $"敌对目标 {FormatHostileType(settings.HostileType)}，忽略非任务敌人 {OnOff(settings.IgnoreNonFateInFate)}，优先迷失者 {OnOff(settings.ForlornPriority)}";

    internal static string FormatHostileType(string type)
        => type == DesiredHostileType ? "所有可攻击目标" : type;

    private static string OnOff(bool value) => value ? "开" : "关";
}

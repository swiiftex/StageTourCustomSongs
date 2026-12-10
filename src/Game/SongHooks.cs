using System;
using System.Runtime.InteropServices;
using Il2CppCysharp.Threading.Tasks;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Il2CppRebirthClient;
using Il2CppRebirthClient.Common.Achievements;
using Il2CppRebirthClient.Common.Audio;
using Il2CppRebirthClient.Common.Helpers;
using Il2CppRebirthClient.Common.Progression;
using Il2CppRebirthClient.Common.Song;
using Il2CppRebirthClient.Gameplay;
using Il2CppRebirthCommon.Info;
using Il2CppRebirthCommon.Parsing;
using Il2CppRebirthCommon.Song;
using Il2CppSystem.Threading;
using StageTourCustomSongs.Audio;

namespace StageTourCustomSongs.Game;

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate IntPtr NativeCall4(IntPtr a, IntPtr b, IntPtr c, IntPtr d);

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate IntPtr NativeLoadAudio(IntPtr song, float speed, IntPtr cancellation, IntPtr excludedStems, IntPtr method);

/// <summary>
/// The game's song loading and online reporting, gated natively (see <see cref="NativeGate"/>).
/// Custom songs are answered here; the game's own songs never enter this code.
/// </summary>
internal static unsafe class SongHooks
{
    private static readonly NativeCall4 LoadChartDetour = LoadChart;
    private static readonly NativeCall4 LoadLipSyncDetour = LoadLipSync;
    private static readonly NativeLoadAudio LoadAudioDetour = LoadAudio;

    private static (int Size, int Result) _chartTask;
    private static (int Size, int Result) _lipSyncTask;

    public static bool PlayingCustom => *NativeGate.PlayingCustomFlag != 0;

    /// <summary>Gates every online report first, then song loading. Throws if any gate cannot be placed.</summary>
    public static void Install()
    {
        NativeGate.Init();

        // Nothing about a custom song is reported online.
        NativeGate.SkipWhilePlayingCustom<NativeCall4>(typeof(GameplayAnalyticsReporter).GetMethod(nameof(GameplayAnalyticsReporter.TrySubmit))!, GateSkip.Void);
        NativeGate.SkipWhilePlayingCustom<NativeCall4>(typeof(GameplayManager).GetMethod(nameof(GameplayManager.SendOnlinePlayData))!, GateSkip.Zero);
        NativeGate.SkipWhilePlayingCustom<NativeCall4>(typeof(GameplayManager).GetMethod(nameof(GameplayManager.StartPerformanceServer))!, GateSkip.Struct16);
        NativeGate.SkipWhilePlayingCustom<NativeCall4>(typeof(GameplayManager).GetMethod(nameof(GameplayManager.EndPerformanceServer))!, GateSkip.Struct16);
        NativeGate.SkipWhilePlayingCustom<NativeCall4>(typeof(GameplayManager).GetMethod(nameof(GameplayManager.SaveReplayAndStats))!, GateSkip.Void);
        NativeGate.SkipWhilePlayingCustom<NativeCall4>(typeof(GameplayManager).GetMethod(nameof(GameplayManager.UpdateSectionStats))!, GateSkip.Void);
        NativeGate.SkipForCustomSong<NativeCall4>(typeof(ProgressionTracker).GetMethod(nameof(ProgressionTracker.UpdateSongStats))!, GateRegister.Rdx, GateSkip.Zero);
        NativeGate.SkipForCustomSong<NativeCall4>(typeof(ProgressionTracker).GetMethod(nameof(ProgressionTracker.UpdateSectionStats))!, GateRegister.Rdx, GateSkip.Zero);
        NativeGate.SkipForCustomSong<NativeCall4>(typeof(AchievementManager).GetMethod(nameof(AchievementManager.ApplyResultStats))!, GateRegister.Rdx, GateSkip.Void);

        // Loading: these return UniTask<T> through a hidden pointer in rcx, so the song is in rdx.
        _chartTask = TaskLayout<Chart>();
        _lipSyncTask = TaskLayout<LipSyncData>();
        NativeGate.ForkOnSong(typeof(SongEntryExtensions).GetMethod(nameof(SongEntryExtensions.LoadChart), new[] { typeof(SongEntry), typeof(CancellationToken) })!,
            GateRegister.Rdx, LoadChartDetour, clearsPlayingFlag: true);
        NativeGate.ForkOnSong(typeof(SongEntryExtensions).GetMethod(nameof(SongEntryExtensions.LoadLipSync), new[] { typeof(SongEntry), typeof(CancellationToken) })!,
            GateRegister.Rdx, LoadLipSyncDetour);
        NativeGate.ForkOnSong(typeof(BankSongAudio).GetMethod(nameof(BankSongAudio.Load), new[] { typeof(SongEntry), typeof(float), typeof(CancellationToken), typeof(Il2CppStructArray<SongStem>) })!,
            GateRegister.Rcx, LoadAudioDetour);
    }

    /// <summary>SongEntryExtensions.LoadChart(SongEntry, CancellationToken) for a custom song: a finished UniTask&lt;Chart&gt;.</summary>
    private static IntPtr LoadChart(IntPtr result, IntPtr song, IntPtr cancellation, IntPtr method)
    {
        *NativeGate.PlayingCustomFlag = 1;
        IntPtr chart = IntPtr.Zero;
        try
        {
            if (Find(song) is { } custom)
            {
                chart = SongNode.LoadChart(custom.Song.Id, custom.Span(), CancellationToken.None)?.Pointer ?? IntPtr.Zero;
                CustomSongsMod.Log.Msg($"Loaded the chart of {custom.Song.Ini.Name}{(chart == IntPtr.Zero ? ": the game could not read it" : "")}.");
            }
        }
        catch (Exception e)
        {
            CustomSongsMod.Log.Error("Could not load a custom chart: " + e);
        }

        return Finished(result, _chartTask, chart);
    }

    private static IntPtr LoadLipSync(IntPtr result, IntPtr song, IntPtr cancellation, IntPtr method)
    {
        IntPtr lipSync = IntPtr.Zero;
        try
        {
            if (Find(song) is { } custom)
            {
                var data = SongNode.LoadLipSync(custom.Song.Id, custom.Span(), CancellationToken.None) ?? new LipSyncData();
                data.Visemes ??= new Il2CppSystem.Collections.Generic.List<LipSyncViseme>();
                // The singer's lip sync reads the frame it is on, starting at frame 0, so it needs at least one.
                // One frame at the start with no mouth shape keeps the mouth at rest.
                if (data.Visemes.Count == 0) data.Visemes.Add(new LipSyncViseme());
                lipSync = data.Pointer;
            }
        }
        catch (Exception e)
        {
            CustomSongsMod.Log.Error("Could not load custom lip sync: " + e);
        }

        return Finished(result, _lipSyncTask, lipSync);
    }

    /// <summary>BankSongAudio.Load for a custom song. The game runs it on a worker thread.</summary>
    private static IntPtr LoadAudio(IntPtr song, float speed, IntPtr cancellation, IntPtr excludedStems, IntPtr method)
    {
        try
        {
            var entry = new SongEntry(song);
            if (!GameSongs.ById.TryGetValue(entry.Id, out var custom)) return IntPtr.Zero;

            uint excluded = 0;
            if (excludedStems != IntPtr.Zero)
            {
                foreach (var stem in new Il2CppStructArray<SongStem>(excludedStems)) excluded |= 1u << (int)stem;
            }

            // A CancellationToken is its source, passed by value: one pointer, null for CancellationToken.None.
            var source = cancellation == IntPtr.Zero ? null : new CancellationTokenSource(cancellation);
            var audio = CustomSongAudio.Create(entry, custom.Song.Id, custom.Song.Stems, custom.Song.LengthMs, speed, excluded,
                () => source is not null && source.IsCancellationRequested,
                line => CustomSongsMod.Log.Warning($"{custom.Song.Ini.Name}: {line}"));
            return audio?.Pointer ?? IntPtr.Zero;
        }
        catch (OperationCanceledException)
        {
            return IntPtr.Zero; // a preview the player scrolled past
        }
        catch (Exception e)
        {
            CustomSongsMod.Log.Error("Could not load custom song audio: " + e);
            return IntPtr.Zero;
        }
    }

    private static GameSong? Find(IntPtr song)
    {
        var id = new SongEntry(song).Id;
        return id is not null && GameSongs.ById.TryGetValue(id, out var custom) ? custom : null;
    }

    /// <summary>Writes a finished UniTask&lt;T&gt; (no source, just the result) into the caller's return buffer.</summary>
    private static IntPtr Finished(IntPtr buffer, (int Size, int Result) layout, IntPtr value)
    {
        new Span<byte>((void*)buffer, layout.Size).Clear();
        *(IntPtr*)((byte*)buffer + layout.Result) = value;
        return buffer;
    }

    /// <summary>The size of UniTask&lt;T&gt; and where its result is, read from the game.</summary>
    private static (int Size, int Result) TaskLayout<T>() where T : Il2CppObjectBase
    {
        var cls = Il2CppClassPointerStore<UniTask<T>>.NativeClassPtr;
        if (cls == IntPtr.Zero) throw new InvalidOperationException($"UniTask<{typeof(T).Name}> is not in the game");
        var field = IL2CPP.il2cpp_class_get_field_from_name(cls, "result"); // also lays the class out
        if (field == IntPtr.Zero) throw new InvalidOperationException($"UniTask<{typeof(T).Name}> has no result field");
        uint align = 0;
        var size = IL2CPP.il2cpp_class_value_size(cls, ref align);
        var offset = (int)IL2CPP.il2cpp_field_get_offset(field) - 2 * IntPtr.Size; // field offsets count the object header
        if (size < IntPtr.Size || offset < 0 || offset + IntPtr.Size > size) throw new InvalidOperationException($"unexpected UniTask<{typeof(T).Name}> layout ({size}, {offset})");
        return (size, offset);
    }
}

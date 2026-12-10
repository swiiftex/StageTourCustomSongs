using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using Il2CppRebirthClient.Common.Audio;
using Il2CppRebirthCommon.Song;

namespace StageTourCustomSongs.Audio;

/// <summary>
/// Builds a custom song's audio the way the game builds its own: one instance of the game's song event, whose
/// programmer instruments (one per stem) are given the custom song's files. Done through FMOD's C API, so the
/// stem callback is plain native code and never runs game code on FMOD's thread.
/// </summary>
internal static unsafe class CustomSongAudio
{
    private const string SongEventPath = "event:/Music/SongInstance";

    private static IntPtr _studio;
    private static IntPtr _core;
    private static IntPtr _songEvent;

    /// <summary>Instrument names FMOD asked for, with the stem given; the mod writes them to its log.</summary>
    public static readonly System.Collections.Concurrent.ConcurrentQueue<string> Log = new();

    /// <summary>Remembers FMOD's systems. Call on the main thread once the game's FMOD is up.</summary>
    public static void Init(IntPtr studioSystem, Fmod.Guid songEventId)
    {
        _studio = studioSystem;
        Fmod.Check(Fmod.FMOD_Studio_System_GetCoreSystem(_studio, out _core), "find the core system");
        int result;
        fixed (byte* path = Fmod.Utf8(SongEventPath)) result = Fmod.FMOD_Studio_System_GetEvent(_studio, path, out _songEvent);
        if (result != Fmod.OK)
        {
            Fmod.Check(Fmod.FMOD_Studio_System_GetEventByID(_studio, &songEventId, out _songEvent), "find the song event");
        }
    }

    public static bool Ready => _songEvent != IntPtr.Zero;

    public static SongAudio Create(SongEntry song, string id, Dictionary<Stem, List<string>> files, long lengthMs, float speed,
        uint excludedMask, Func<bool> cancelled, Action<string> log)
    {
        if (!Ready) throw new InvalidOperationException("the game's song event was not found");

        var sounds = StemSounds.Prepare(_core, files, excludedMask, log, cancelled);
        var handle = GCHandle.Alloc(sounds);
        IntPtr instance = IntPtr.Zero;
        try
        {
            Fmod.Check(Fmod.FMOD_Studio_EventDescription_CreateInstance(_songEvent, out instance), "create the song event");
            Fmod.Check(Fmod.FMOD_Studio_EventInstance_SetUserData(instance, GCHandle.ToIntPtr(handle)), "attach the stems");
            Fmod.Check(Fmod.FMOD_Studio_EventInstance_SetCallback(instance, CallbackPointer,
                Fmod.CallbackCreateProgrammerSound | Fmod.CallbackDestroyProgrammerSound | Fmod.CallbackDestroyed), "set the stem callback");

            // The same steps as the game's SongAudio.CreateEventInstance: start paused, let go of our reference.
            Fmod.FMOD_Studio_EventInstance_SetPaused(instance, 1);
            Fmod.Check(Fmod.FMOD_Studio_EventInstance_Start(instance), "start the song event");
            Fmod.FMOD_Studio_EventInstance_Release(instance);
            Fmod.FMOD_Studio_System_FlushCommands(_studio);
        }
        catch
        {
            sounds.Dispose();
            if (instance == IntPtr.Zero) handle.Free();
            throw;
        }

        var clock = Stopwatch.StartNew();
        while (clock.ElapsedMilliseconds < 10_000 && !cancelled())
        {
            if (Fmod.FMOD_Studio_EventInstance_GetPlaybackState(instance, out var state) != Fmod.OK || state != Fmod.PlaybackStarting) break;
            Thread.Sleep(5);
        }

        var eventInstance = new Il2CppFMOD.Studio.EventInstance { handle = instance };
        return new SongAudio(eventInstance, id, (int)Math.Clamp(lengthMs, 0, int.MaxValue), speed);
    }

    // A delegate kept alive for the whole session, so its native entry point stays valid for FMOD.
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int EventCallback(uint type, IntPtr instance, IntPtr parameters);

    private static readonly EventCallback Callback = OnEvent;
    private static readonly IntPtr CallbackPointer = Marshal.GetFunctionPointerForDelegate(Callback);

    private static int OnEvent(uint type, IntPtr instance, IntPtr parameters)
    {
        try
        {
            if (Fmod.FMOD_Studio_EventInstance_GetUserData(instance, out var data) != Fmod.OK || data == IntPtr.Zero) return Fmod.OK;
            var handle = GCHandle.FromIntPtr(data);
            if (handle.Target is not StemSounds sounds) return Fmod.OK;
            var props = (Fmod.ProgrammerSoundProperties*)parameters;

            switch (type)
            {
                case Fmod.CallbackCreateProgrammerSound:
                {
                    var name = Fmod.FromUtf8(props->name);
                    var stem = StemFiles.ForInstrument(name);
                    var requests = 1;
                    props->sound = stem is null ? IntPtr.Zero : sounds.Take(stem.Value, out requests);
                    props->subsoundIndex = -1;
                    // The event asks again on every restart; only the first answer per stem is worth a log line.
                    if (requests == 1)
                    {
                        Log.Enqueue($"{name} -> {(stem is null ? "no stem" : stem.ToString())}{(props->sound == IntPtr.Zero ? " (silent)" : "")}");
                    }

                    break;
                }
                case Fmod.CallbackDestroyProgrammerSound:
                    sounds.Return(props->sound);
                    break;
                case Fmod.CallbackDestroyed:
                    Fmod.FMOD_Studio_EventInstance_SetUserData(instance, IntPtr.Zero);
                    sounds.Dispose();
                    handle.Free();
                    break;
            }
        }
        catch (Exception e)
        {
            Log.Enqueue("stem callback failed: " + e.Message);
        }

        return Fmod.OK;
    }
}

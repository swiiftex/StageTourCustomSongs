using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace StageTourCustomSongs.Audio;

/// <summary>
/// Direct calls into the game's own fmodstudio.dll, which carries both the Studio and the core FMOD API.
/// Custom songs use it to create the game's song event with stems of their own.
/// (This FMOD build does not export Sound::readData, so decoded audio is read with Sound::lock.)
/// </summary>
internal static unsafe class Fmod
{
    public const string Dll = "fmodstudio";

    public const int OK = 0;

    // FMOD_MODE
    public const uint LoopOff = 0x1;
    public const uint TwoD = 0x8;
    public const uint CreateStream = 0x80;
    public const uint CreateSample = 0x100;
    public const uint OpenUser = 0x400;
    public const uint AccurateTime = 0x4000;
    public const uint IgnoreTags = 0x2000000;

    // FMOD_TIMEUNIT
    public const uint TimeMs = 0x1;
    public const uint TimePcm = 0x2;
    public const uint TimePcmBytes = 0x4;

    // FMOD_SOUND_FORMAT
    public const int FormatPcm8 = 1;
    public const int FormatPcm16 = 2;
    public const int FormatPcm24 = 3;
    public const int FormatPcm32 = 4;
    public const int FormatPcmFloat = 5;

    /// <summary>Bytes per sample of a PCM format, or 0 for any other.</summary>
    public static int BytesPerSample(int format) => format switch
    {
        FormatPcm8 => 1,
        FormatPcm16 => 2,
        FormatPcm24 => 3,
        FormatPcm32 or FormatPcmFloat => 4,
        _ => 0,
    };

    /// <summary>Sample <paramref name="index"/> of decoded PCM data as a float from -1 to 1.</summary>
    public static float SampleAt(byte* data, int format, long index) => format switch
    {
        FormatPcm8 => (data[index] - 128) / 128f,
        FormatPcm16 => ((short*)data)[index] / 32768f,
        FormatPcm24 => ((data[index * 3] | data[index * 3 + 1] << 8 | (sbyte)data[index * 3 + 2] << 16)) / 8388608f,
        FormatPcm32 => ((int*)data)[index] / 2147483648f,
        _ => ((float*)data)[index],
    };

    // FMOD_STUDIO_EVENT_CALLBACK_TYPE
    public const uint CallbackDestroyed = 0x2;
    public const uint CallbackCreateProgrammerSound = 0x80;
    public const uint CallbackDestroyProgrammerSound = 0x100;

    // FMOD_STUDIO_PLAYBACK_STATE
    public const int PlaybackStarting = 3;

    [StructLayout(LayoutKind.Explicit, Size = 224)]
    public struct CreateSoundExInfo
    {
        [FieldOffset(0)] public int cbsize;
        [FieldOffset(4)] public uint length;
        [FieldOffset(12)] public int numchannels;
        [FieldOffset(16)] public int defaultfrequency;
        [FieldOffset(20)] public int format;
        [FieldOffset(24)] public uint decodebuffersize;
        [FieldOffset(56)] public IntPtr pcmreadcallback;
        [FieldOffset(64)] public IntPtr pcmsetposcallback;
        [FieldOffset(104)] public IntPtr userdata;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct ProgrammerSoundProperties
    {
        public IntPtr name;
        public IntPtr sound;
        public int subsoundIndex;
    }

    [StructLayout(LayoutKind.Sequential, Size = 16)]
    public struct Guid
    {
        public int A, B, C, D;
    }

    [DllImport(Dll)] public static extern int FMOD_Studio_System_GetEvent(IntPtr system, byte* path, out IntPtr description);
    [DllImport(Dll)] public static extern int FMOD_Studio_System_GetEventByID(IntPtr system, Guid* id, out IntPtr description);
    [DllImport(Dll)] public static extern int FMOD_Studio_System_GetCoreSystem(IntPtr system, out IntPtr core);
    [DllImport(Dll)] public static extern int FMOD_Studio_System_FlushCommands(IntPtr system);
    [DllImport(Dll)] public static extern int FMOD_Studio_EventDescription_CreateInstance(IntPtr description, out IntPtr instance);
    [DllImport(Dll)] public static extern int FMOD_Studio_EventInstance_SetCallback(IntPtr instance, IntPtr callback, uint mask);
    [DllImport(Dll)] public static extern int FMOD_Studio_EventInstance_SetUserData(IntPtr instance, IntPtr userData);
    [DllImport(Dll)] public static extern int FMOD_Studio_EventInstance_GetUserData(IntPtr instance, out IntPtr userData);
    [DllImport(Dll)] public static extern int FMOD_Studio_EventInstance_SetPaused(IntPtr instance, int paused);
    [DllImport(Dll)] public static extern int FMOD_Studio_EventInstance_Start(IntPtr instance);
    [DllImport(Dll)] public static extern int FMOD_Studio_EventInstance_Release(IntPtr instance);
    [DllImport(Dll)] public static extern int FMOD_Studio_EventInstance_GetPlaybackState(IntPtr instance, out int state);

    [DllImport(Dll)] public static extern int FMOD_System_CreateSound(IntPtr system, byte* nameOrData, uint mode, CreateSoundExInfo* exinfo, out IntPtr sound);
    [DllImport(Dll)] public static extern int FMOD_Sound_Release(IntPtr sound);
    [DllImport(Dll)] public static extern int FMOD_Sound_GetLength(IntPtr sound, out uint length, uint unit);
    [DllImport(Dll)] public static extern int FMOD_Sound_GetFormat(IntPtr sound, out int type, out int format, out int channels, out int bits);
    [DllImport(Dll)] public static extern int FMOD_Sound_GetDefaults(IntPtr sound, out float frequency, out int priority);
    [DllImport(Dll)] public static extern int FMOD_Sound_Lock(IntPtr sound, uint offset, uint length, out IntPtr ptr1, out IntPtr ptr2, out uint len1, out uint len2);
    [DllImport(Dll)] public static extern int FMOD_Sound_GetUserData(IntPtr sound, out IntPtr userData);
    [DllImport(Dll)] public static extern int FMOD_Sound_Unlock(IntPtr sound, IntPtr ptr1, IntPtr ptr2, uint len1, uint len2);

    /// <summary>Makes "fmodstudio" and "opus" resolve to the copies the game ships.</summary>
    public static void Bind(string gameDataDir)
    {
        NativeLibrary.SetDllImportResolver(typeof(Fmod).Assembly, (name, _, _) =>
        {
            var file = name switch
            {
                Dll => "fmodstudio.dll",
                Decoding.Opus.Dll => "opus.dll",
                _ => null,
            };
            if (file is null) return IntPtr.Zero;
            return NativeLibrary.TryLoad(Path.Combine(gameDataDir, "Plugins", "x86_64", file), out var handle) ? handle : IntPtr.Zero;
        });
    }

    public static void Check(int result, string what)
    {
        if (result != OK) throw new InvalidOperationException($"FMOD could not {what} (error {result})");
    }

    public static byte[] Utf8(string s) => Encoding.UTF8.GetBytes(s + "\0");

    public static string? FromUtf8(IntPtr p) => p == IntPtr.Zero ? null : Marshal.PtrToStringUTF8(p);

    /// <summary>A stream that decodes the file as it plays.</summary>
    public static IntPtr OpenStream(IntPtr core, string path)
    {
        var info = new CreateSoundExInfo { cbsize = sizeof(CreateSoundExInfo) };
        fixed (byte* p = Utf8(path))
        {
            Check(FMOD_System_CreateSound(core, p, CreateStream | LoopOff | TwoD | AccurateTime | IgnoreTags, &info, out var sound), $"open {Path.GetFileName(path)}");
            return sound;
        }
    }

    /// <summary>The whole file decoded into memory, so its samples can be read with Lock.</summary>
    public static IntPtr Decode(IntPtr core, string path)
    {
        var info = new CreateSoundExInfo { cbsize = sizeof(CreateSoundExInfo) };
        fixed (byte* p = Utf8(path))
        {
            Check(FMOD_System_CreateSound(core, p, CreateSample | LoopOff | TwoD | AccurateTime | IgnoreTags, &info, out var sound), $"decode {Path.GetFileName(path)}");
            return sound;
        }
    }

    /// <summary>An empty 16-bit sample of the given size, to be filled with Lock.</summary>
    public static IntPtr CreatePcm16(IntPtr core, int channels, int rate, uint bytes)
    {
        var info = new CreateSoundExInfo
        {
            cbsize = sizeof(CreateSoundExInfo),
            length = bytes,
            numchannels = channels,
            defaultfrequency = rate,
            format = FormatPcm16,
        };
        Check(FMOD_System_CreateSound(core, null, OpenUser | CreateSample | LoopOff | TwoD, &info, out var sound), "create a mixed stem");
        return sound;
    }
}

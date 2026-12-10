using System.Collections.Generic;

namespace StageTourCustomSongs.Charts;

/// <summary>Works out strum and hopo notes the way Clone Hero and YARG do.</summary>
public static class GuitarStyles
{
    /// <summary>
    /// A single note close enough after a different note is a natural hopo; chords and the first note strum.
    /// Forcing then flips (.chart) or sets (MIDI) that state. Taps stay taps.
    /// </summary>
    public static void Apply(List<GuitarChord> chords, long hopoThreshold)
    {
        GuitarChord? previous = null;
        foreach (var chord in chords)
        {
            if (chord.Style != NoteStyle.Tap)
            {
                var natural = previous is not null
                    && chord.LaneCount == 1
                    && chord.LaneMask != 1 // open notes only hopo when forced
                    && chord.LaneMask != previous.LaneMask
                    && chord.Tick - previous.Tick <= hopoThreshold;

                var hopo = chord.Force switch
                {
                    ForceKind.Flip => !natural,
                    ForceKind.Hopo => true,
                    ForceKind.Strum => false,
                    _ => natural,
                };

                // The very first note cannot be a hopo: there is nothing to hammer on from.
                chord.Style = hopo && previous is not null ? NoteStyle.Hopo : NoteStyle.Strum;
            }

            previous = chord;
        }
    }
}

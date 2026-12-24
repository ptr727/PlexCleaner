namespace PlexCleaner;

internal class AudioProps(MediaProps mediaProps) : TrackProps(TrackType.Audio, mediaProps)
{
    // Only set for MkvMerge
    public int Channels { get; set; }

    // Required
    // Format = track.Codec;
    // Codec = track.Properties.CodecId;
    public override bool Create(MkvToolJsonSchema.Track track)
    {
        Channels = track.Properties.AudioChannels;
        return base.Create(track);
    }

    // Required
    // Format = track.CodecName;
    // Codec = track.CodecLongName;
    public override bool Create(FfMpegToolJsonSchema.Track track) => base.Create(track);

    // Required
    // Format = track.Format;
    // Codec = track.CodecId;
    public override bool Create(MediaInfoToolJsonSchema.Track track) => base.Create(track);
}

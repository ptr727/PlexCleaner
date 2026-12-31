using System.Diagnostics;
using CliWrap;
using CliWrap.Buffered;

// https://mkvtoolnix.download/doc/mkvpropedit.html

// mkvpropedit [options] {source-filename} {actions}

// https://codeberg.org/mbunkus/mkvtoolnix/wiki/About-track-UIDs,-track-numbers-and-track-IDs
// Use @ designation for track number from matroska header as discovered with mkvmerge identify

namespace PlexCleaner;

internal partial class MkvPropEdit
{
    internal class Tool : MediaTool
    {
        public override ToolFamily GetToolFamily() => ToolFamily.MkvToolNix;

        public override ToolType GetToolType() => ToolType.MkvPropEdit;

        protected override string GetToolNameWindows() => "mkvpropedit.exe";

        protected override string GetToolNameLinux() => "mkvpropedit";

        public IGlobalOptions GetBuilder() => Builder.Create(GetToolPath());

        // mkvpropedit, like all mkvtoolnix tools, writes errors to stdout, not stderr
        protected override string GetErrorOutput(BufferedCommandResult result) =>
            result.StandardOutput;

        public override async Task<MediaToolInfo?> GetInstalledVersionAsync(
            CancellationToken killToken,
            CancellationToken stopToken
        )
        {
            // Get version info
            MediaToolInfo mediaToolInfo = new(this) { FileName = GetToolPath() };
            Command command = Builder.Version(GetToolPath());
            BufferedCommandResult? result = await ExecuteAsync(command, killToken, stopToken);
            return
                result is { ExitCode: 0 }
                && MkvMerge.Tool.GetVersion(result.StandardOutput, mediaToolInfo)
                ? mediaToolInfo
                : null;
        }

        protected override Task<MediaToolInfo?> GetLatestVersionWindowsAsync(
            CancellationToken stopToken
        ) => throw new NotImplementedException();

        public async Task<bool> SetTrackLanguageAsync(
            string fileName,
            MediaProps mediaProps,
            CancellationToken killToken,
            CancellationToken stopToken,
            bool includeUndefined = false
        )
        {
            // Build command line
            Command command = GetBuilder()
                .GlobalOptions(options => options.Default())
                .InputOptions(options =>
                    options
                        .InputFile(fileName)
                        .Default()
                        .Add(options =>
                        {
                            // Set track language if defined, or undefined too when overwriting an invalid tag
                            Debug.Assert(mediaProps.Parser == ToolType.MkvMerge);
                            mediaProps
                                .GetTrackList()
                                .Where(item =>
                                    includeUndefined || !Language.IsUndefined(item.LanguageAny)
                                )
                                .ToList()
                                .ForEach(item =>
                                    options.EditTrack(item.Number).SetLanguage(item.LanguageAny)
                                );
                            return options;
                        })
                )
                .Build();

            // Execute command
            BufferedCommandResult? result = await ExecuteAsync(command, killToken, stopToken);
            return result != null
                && (result.ExitCode is 0 || LogFailedResult(result, fileName, stopToken));
        }

        public async Task<bool> SetTrackFlagsAsync(
            string fileName,
            MediaProps mediaProps,
            CancellationToken killToken,
            CancellationToken stopToken
        )
        {
            // Build command line
            Command command = GetBuilder()
                .GlobalOptions(options => options.Default())
                .InputOptions(options =>
                    options
                        .InputFile(fileName)
                        .Default()
                        .Add(options =>
                        {
                            // Set all flags for this track
                            Debug.Assert(mediaProps.Parser == ToolType.MkvMerge);
                            mediaProps
                                .GetTrackList()
                                .Where(item => item.Flags != TrackProps.FlagsType.None)
                                .ToList()
                                .ForEach(item =>
                                    options.EditTrack(item.Number).SetFlags(item.Flags)
                                );

                            return options;
                        })
                )
                .Build();

            // Execute command
            BufferedCommandResult? result = await ExecuteAsync(command, killToken, stopToken);
            return result != null
                && (result.ExitCode is 0 || LogFailedResult(result, fileName, stopToken));
        }

        // A new file marks tracks as default on its own, so a default flag that is not set is cleared
        // A flag that only the title implies was not set in the original, so it is left out
        public async Task<bool> RestoreTrackFlagsAsync(
            string fileName,
            IEnumerable<TrackProps> trackList,
            CancellationToken killToken,
            CancellationToken stopToken
        )
        {
            // Build command line
            Command command = GetBuilder()
                .GlobalOptions(options => options.Default())
                .InputOptions(options =>
                {
                    _ = options.InputFile(fileName).Default();
                    foreach (TrackProps item in trackList)
                    {
                        TrackProps.FlagsType flags = item.Flags & ~item.TitleFlags;
                        _ = options
                            .EditTrack(item.Number)
                            .SetFlags(flags)
                            .ClearFlags(TrackProps.FlagsType.Default & ~flags);
                    }
                })
                .Build();

            // Execute command
            BufferedCommandResult? result = await ExecuteAsync(command, killToken, stopToken);
            return result != null
                && (result.ExitCode is 0 || LogFailedResult(result, fileName, stopToken));
        }

        public async Task<bool> ClearDefaultFlagsAsync(
            string fileName,
            IEnumerable<TrackProps> trackList,
            CancellationToken killToken,
            CancellationToken stopToken
        )
        {
            // Build command line
            Command command = GetBuilder()
                .GlobalOptions(options => options.Default())
                .InputOptions(options =>
                    options
                        .InputFile(fileName)
                        .Default()
                        .Add(options =>
                        {
                            // Clear the Default flag on each track, MkvMerge track numbers
                            trackList
                                .ToList()
                                .ForEach(item =>
                                    options
                                        .EditTrack(item.Number)
                                        .ClearFlags(TrackProps.FlagsType.Default)
                                );
                            return options;
                        })
                )
                .Build();

            // Execute command
            BufferedCommandResult? result = await ExecuteAsync(command, killToken, stopToken);
            return result != null
                && (result.ExitCode is 0 || LogFailedResult(result, fileName, stopToken));
        }

        public async Task<bool> ClearTagsAsync(
            string fileName,
            MediaProps mediaProps,
            CancellationToken killToken,
            CancellationToken stopToken
        )
        {
            // Build command line
            Command command = GetBuilder()
                .GlobalOptions(options => options.Default())
                .InputOptions(options =>
                    options
                        .InputFile(fileName)
                        .Default()
                        // Delete all tags and title
                        .Tags()
                        .Add("all:")
                        .Delete()
                        .Add("title")
                        .Add(options =>
                        {
                            // Delete track titles if the title is not used as a flag
                            Debug.Assert(mediaProps.Parser == ToolType.MkvMerge);
                            mediaProps
                                .GetTrackList()
                                .Where(item => !item.TitleContainsFlag())
                                .ToList()
                                .ForEach(item =>
                                    options.EditTrack(item.Number).Delete().Add("name")
                                );

                            return options;
                        })
                )
                .Build();

            // Execute command
            BufferedCommandResult? result = await ExecuteAsync(command, killToken, stopToken);
            return result != null
                && (result.ExitCode is 0 || LogFailedResult(result, fileName, stopToken));
        }

        public async Task<bool> ClearAttachmentsAsync(
            string fileName,
            MediaProps mediaProps,
            CancellationToken killToken,
            CancellationToken stopToken
        )
        {
            // Build command line
            Command command = GetBuilder()
                .GlobalOptions(options => options.Default())
                .InputOptions(options =>
                    options
                        .InputFile(fileName)
                        .Default()
                        .Add(options =>
                        {
                            // Delete all attachments
                            Debug.Assert(mediaProps.Parser == ToolType.MkvMerge);
                            for (int i = 0; i < mediaProps.Attachments; i++)
                            {
                                _ = options.DeleteAttachment(i);
                            }

                            return options;
                        })
                )
                .Build();

            // Execute command
            BufferedCommandResult? result = await ExecuteAsync(command, killToken, stopToken);
            return result != null
                && (result.ExitCode is 0 || LogFailedResult(result, fileName, stopToken));
        }
    }
}

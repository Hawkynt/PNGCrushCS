using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;
using Hawkynt.NativeForms;

namespace Crush.Viewer;

/// <summary>Asks which container and codec a video should be written as, and where.</summary>
/// <remarks>
/// The first codec offered is "keep it", which copies the coded packets across unchanged — the
/// lossless choice whenever only the container needs to change. Any other codec re-encodes the video.
/// </remarks>
internal sealed class VideoConvertDialog : DialogForm {

  private const string _KEEP = "Keep the coded video (remux, lossless)";
  private const string _CAIMANS_REENCODE = "Caimans 2.2 (re-encode in original cartridge, lossy)";

  private readonly ComboBox _container;
  private readonly ComboBox _codec;
  private readonly TextBox _destination;
  private readonly CheckBox _overwrite;

  internal VideoConvertDialog(VideoDocument video, string destination) : base("Convert this video") {
    this.AddNote($"{video.File.Name}: {video.Container.Name}, {video.CodecName}, {video.Video.Width} x {video.Video.Height}.");

    // These writers need container data from a matching source.
    var containers = VideoService.WritableContainers.Where(e => e.Format == video.Container.Format
      || e.Format is not (VideoFormat.Caimans22 or VideoFormat.CaimansPro or VideoFormat.Nxv)).ToList();
    this._container = this.AddRow("Container", new ComboBox {
      DropDownStyle = ComboBoxStyle.DropDownList,
      DisplaySelector = static o => o is VideoFormatEntry entry ? $"{entry.Name} ({entry.PrimaryExtension})" : "",
    });
    foreach (var entry in containers)
      this._container.Items.Add(entry);
    this._container.SelectedIndex = Math.Max(0, containers.ToList().FindIndex(e => e.Format == video.Container.Format));

    this._codec = this.AddRow("Video codec", new ComboBox {
      DropDownStyle = ComboBoxStyle.DropDownList,
      DisplaySelector = static o => o switch {
        // An encoder without a FourCC is named by its codec ID.
        VideoCodecEncoderEntry entry => $"{entry.CodecName} ({(entry.Codec == CodecTag.None ? entry.CodecId ?? "raw" : entry.Codec.ToString())})",
        string text => text,
        _ => "",
      },
    });
    this._codec.Items.Add(_KEEP);
    if (video.Container.Format == VideoFormat.Caimans22)
      this._codec.Items.Add(_CAIMANS_REENCODE);
    // The generic transcode path supplies a FourCC. These encoders also need a layout from the source.
    foreach (var encoder in VideoService.Encoders.Where(static e => e.CodecName is not
      ("Caimans 2.2 GBA Video" or "Caimans Pro GBA Video" or "NXV RGB565")))
      this._codec.Items.Add(encoder);
    this._codec.SelectedIndex = 0;

    this._destination = this.AddRow("Into folder", new TextBox { Text = destination });
    var browse = this.AddWide(new Button { Text = "Choose folder…" });
    browse.Click += (_, _) => {
      var picker = new FolderBrowserDialog { Title = "Destination folder", SelectedPath = this._destination.Text };
      if (picker.ShowDialog() == DialogResult.OK && !string.IsNullOrWhiteSpace(picker.SelectedPath))
        this._destination.Text = picker.SelectedPath;
    };

    this._overwrite = this.AddWide(new CheckBox { Text = "Replace a file that is already there" });
    this.AddButtons("Convert");
  }

  /// <summary>The container picked.</summary>
  internal VideoFormatEntry Container => (VideoFormatEntry)this._container.SelectedItem!;

  /// <summary>The codec to re-encode as, or <c>null</c> to keep the coded video.</summary>
  internal CodecTag? Codec => this._codec.SelectedItem is VideoCodecEncoderEntry entry ? entry.Codec : null;

  /// <summary>The codec ID that, with <see cref="Codec"/>, selects an encoder without a FourCC.</summary>
  internal string? CodecId => (this._codec.SelectedItem as VideoCodecEncoderEntry)?.CodecId;

  /// <summary>Whether to re-encode video using the original 2.2 cartridge template.</summary>
  internal bool ReencodeCaimans22 => this._codec.SelectedItem is string text && text == _CAIMANS_REENCODE;

  /// <summary>The folder the result goes into.</summary>
  internal DirectoryInfo Destination => new(this._destination.Text.Trim());

  /// <summary>Whether an existing file of the same name may be replaced.</summary>
  internal bool Overwrite => this._overwrite.Checked;

  protected override bool Validate(out string error) {
    if (this._container.SelectedItem is not VideoFormatEntry container) {
      error = "Pick a container to write.";
      return false;
    }

    if (this.ReencodeCaimans22 && container.Format != VideoFormat.Caimans22) {
      error = "Caimans 2.2 re-encoding requires the original cartridge format.";
      return false;
    }

    var path = this._destination.Text.Trim();
    if (path.Length == 0) {
      error = "Name a folder for the result.";
      return false;
    }

    try {
      _ = Path.GetFullPath(path);
    } catch (Exception ex) {
      error = $"That is not a usable path: {ex.Message}";
      return false;
    }

    error = "";
    return true;
  }
}

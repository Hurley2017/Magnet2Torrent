import 'package:flutter/services.dart';
import 'package:url_launcher/url_launcher.dart';

/// Abstraction for BitTorrent downloads & streaming playback on Android.
///
/// The current v0.1 implementation ([ExternalIntentTorrentEngine]) hands
/// `magnet:?` URIs off cleanly to any installed Android BitTorrent client
/// (e.g., LibreTorrent, Flud, BiglyBT) and exposes a documented
/// [NativeBridgeTorrentEngineStub] contract for plugging in an embedded
/// `jlibtorrent` or `anacrolix/torrent` (gomobile) + `media_kit` (`libmpv`)
/// backend in a follow-up PR.
abstract class TorrentEngine {
  bool get supportsEmbeddedStreaming;
  String get engineName;

  /// Starts or hands off a torrent download. Returns `true` if handed off/started.
  Future<bool> startDownload({
    required String magnetUri,
    required String title,
  });

  /// Starts streaming playback for a torrent magnet URI.
  Future<bool> startStream({
    required String magnetUri,
    required String title,
    int? fileIndex,
    double resumeSeconds = 0,
  });
}

class ExternalIntentTorrentEngine implements TorrentEngine {
  @override
  bool get supportsEmbeddedStreaming => false;

  @override
  String get engineName => 'External Client Handoff (Magnet Intent)';

  @override
  Future<bool> startDownload({
    required String magnetUri,
    required String title,
  }) =>
      _launchMagnet(magnetUri);

  @override
  Future<bool> startStream({
    required String magnetUri,
    required String title,
    int? fileIndex,
    double resumeSeconds = 0,
  }) =>
      _launchMagnet(magnetUri);

  Future<bool> _launchMagnet(String magnetUri) async {
    final trimmed = magnetUri.trim();
    if (!trimmed.toLowerCase().startsWith('magnet:?')) return false;
    final uri = Uri.tryParse(trimmed);
    if (uri == null) return false;
    try {
      return await launchUrl(uri, mode: LaunchMode.externalApplication);
    } catch (_) {
      return false;
    }
  }
}

/// Placeholder MethodChannel contract for a future native Android engine
/// (recommended: `jlibtorrent` or `gomobile` + `media_kit`).
class NativeBridgeTorrentEngineStub implements TorrentEngine {
  static const MethodChannel _channel =
      MethodChannel('com.mytorrent.mobile/torrent_engine');

  @override
  bool get supportsEmbeddedStreaming => true;

  @override
  String get engineName => 'Native Bridge (Planned: jlibtorrent / gomobile)';

  @override
  Future<bool> startDownload({
    required String magnetUri,
    required String title,
  }) async {
    final ok = await _channel.invokeMethod<bool>('startDownload', {
      'magnetUri': magnetUri,
      'title': title,
    });
    return ok ?? false;
  }

  @override
  Future<bool> startStream({
    required String magnetUri,
    required String title,
    int? fileIndex,
    double resumeSeconds = 0,
  }) async {
    final ok = await _channel.invokeMethod<bool>('startStream', {
      'magnetUri': magnetUri,
      'title': title,
      'fileIndex': fileIndex,
      'resumeSeconds': resumeSeconds,
    });
    return ok ?? false;
  }
}

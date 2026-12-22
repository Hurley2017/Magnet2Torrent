import 'package:flutter/services.dart';
import 'package:http/http.dart' as http;

import '../models/torrent_models.dart';
import 'settings_service.dart';

class ProviderUpdateResult {
  const ProviderUpdateResult({
    required this.hasUpdate,
    required this.latestVersion,
    required this.releaseNotes,
    this.rawJson,
    this.error,
  });

  final bool hasUpdate;
  final String latestVersion;
  final String releaseNotes;
  final String? rawJson;
  final String? error;
}

/// Manages the shared declarative `providers.json` catalog with bundled fallback
/// and user-confirmed OTA updates (mirroring desktop `ProviderConfigManager`).
class ProviderConfigService {
  ProviderConfigService({
    required this.settingsService,
    http.Client? httpClient,
  }) : _http = httpClient ?? http.Client();

  static const String defaultAssetPath = 'assets/providers.json';

  final SettingsService settingsService;
  final http.Client _http;

  ProvidersConfig? _active;
  ProvidersConfig? _pendingConfig;
  String? _pendingRawJson;

  ProvidersConfig get activeConfig {
    final current = _active;
    if (current != null) return current;
    throw StateError('ProviderConfigService.initialize() has not been called.');
  }

  bool get hasPendingUpdate => _pendingConfig != null;
  ProvidersConfig? get pendingConfig => _pendingConfig;

  Future<void> initialize({String? bundledJsonOverride}) async {
    final bundledJson =
        bundledJsonOverride ?? await rootBundle.loadString(defaultAssetPath);
    final bundled = ProvidersConfig.tryParse(bundledJson);
    if (bundled == null) {
      throw StateError('Bundled providers.json failed validation.');
    }

    final cachedJson = settingsService.otaProvidersJson;
    final cached =
        cachedJson != null ? ProvidersConfig.tryParse(cachedJson) : null;

    if (cached != null &&
        _compareSemVer(cached.version, bundled.version) >= 0) {
      _active = cached;
    } else {
      _active = bundled;
    }
  }

  Future<ProviderUpdateResult> checkForUpdate() async {
    final urls = <String>[
      if (activeConfig.defaultRemoteUrl.startsWith('https://'))
        activeConfig.defaultRemoteUrl,
      if (activeConfig.fallbackRemoteUrl.startsWith('https://'))
        activeConfig.fallbackRemoteUrl,
    ];

    String? lastError;
    for (final url in urls) {
      try {
        final resp = await _http
            .get(Uri.parse(url))
            .timeout(const Duration(seconds: 8));
        if (resp.statusCode != 200) {
          lastError = 'HTTP ${resp.statusCode}';
          continue;
        }
        final candidate = ProvidersConfig.tryParse(resp.body);
        if (candidate == null) {
          lastError = 'Invalid providers.json schema';
          continue;
        }
        final isNewer =
            _compareSemVer(candidate.version, activeConfig.version) > 0;
        if (isNewer) {
          _pendingConfig = candidate;
          _pendingRawJson = resp.body;
        }
        return ProviderUpdateResult(
          hasUpdate: isNewer,
          latestVersion: candidate.version,
          releaseNotes: candidate.releaseNotes,
          rawJson: isNewer ? resp.body : null,
        );
      } catch (e) {
        lastError = e.toString();
      }
    }

    return ProviderUpdateResult(
      hasUpdate: false,
      latestVersion: activeConfig.version,
      releaseNotes: '',
      error: lastError ?? 'Could not reach update endpoint',
    );
  }

  Future<bool> applyPendingUpdate() async {
    final pending = _pendingConfig;
    final raw = _pendingRawJson;
    if (pending == null || raw == null) return false;
    _active = pending;
    _pendingConfig = null;
    _pendingRawJson = null;
    await settingsService.saveOtaProvidersJson(raw);
    return true;
  }

  void dismissPendingUpdate() {
    _pendingConfig = null;
    _pendingRawJson = null;
  }

  static int _compareSemVer(String a, String b) {
    List<int> parse(String v) => v
        .split('.')
        .map((p) => int.tryParse(p.replaceAll(RegExp(r'[^0-9]'), '')) ?? 0)
        .toList();
    final pa = parse(a);
    final pb = parse(b);
    for (var i = 0; i < 3; i++) {
      final av = i < pa.length ? pa[i] : 0;
      final bv = i < pb.length ? pb[i] : 0;
      if (av != bv) return av.compareTo(bv);
    }
    return 0;
  }
}

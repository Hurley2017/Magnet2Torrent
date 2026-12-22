import 'dart:convert';

import 'package:shared_preferences/shared_preferences.dart';

import '../models/torrent_models.dart';

/// Persists consent state, watchlist, watch history, search media history,
/// recent searches, download queue/handoffs, and OTA `providers.json`.
class SettingsService {
  SettingsService._(this._prefs);

  static const _kTermsAccepted = 'terms_accepted';
  static const _kRecentSearches = 'recent_searches';
  static const _kSearchMediaHistory = 'search_media_history';
  static const _kWatchlist = 'watchlist';
  static const _kWatchHistory = 'watch_history';
  static const _kDownloads = 'downloads';
  static const _kOtaProvidersJson = 'ota_providers_json';

  static const int maxRecentSearches = 12;
  static const int maxSearchMediaHistory = 25;
  static const int maxWatchHistory = 60;

  final SharedPreferences _prefs;

  static Future<SettingsService> create() async {
    final prefs = await SharedPreferences.getInstance();
    return SettingsService._(prefs);
  }

  bool get termsAccepted => _prefs.getBool(_kTermsAccepted) ?? false;
  Future<void> setTermsAccepted(bool accepted) =>
      _prefs.setBool(_kTermsAccepted, accepted);

  String? get otaProvidersJson => _prefs.getString(_kOtaProvidersJson);
  Future<void> saveOtaProvidersJson(String rawJson) =>
      _prefs.setString(_kOtaProvidersJson, rawJson);

  List<String> getRecentSearches() =>
      _prefs.getStringList(_kRecentSearches) ?? const [];

  Future<void> addRecentSearch(String query) async {
    final q = query.trim();
    if (q.isEmpty) return;
    final list = List<String>.from(getRecentSearches())
      ..removeWhere((e) => e.toLowerCase() == q.toLowerCase())
      ..insert(0, q);
    while (list.length > maxRecentSearches) {
      list.removeLast();
    }
    await _prefs.setStringList(_kRecentSearches, list);
  }

  Future<void> clearRecentSearches() async {
    await _prefs.remove(_kRecentSearches);
    await _prefs.remove(_kSearchMediaHistory);
  }

  List<RecentSearchMediaEntry> getSearchMediaHistory() =>
      _readJsonList(_kSearchMediaHistory, RecentSearchMediaEntry.fromJson);

  Future<void> saveSearchMediaHistory(List<RecentSearchMediaEntry> items) =>
      _writeJsonList(
        _kSearchMediaHistory,
        items.take(maxSearchMediaHistory).map((e) => e.toJson()).toList(),
      );

  List<LibraryItem> getWatchlist() =>
      _readJsonList(_kWatchlist, LibraryItem.fromJson);

  Future<void> saveWatchlist(List<LibraryItem> items) =>
      _writeJsonList(_kWatchlist, items.map((e) => e.toJson()).toList());

  List<WatchHistoryEntry> getWatchHistory() =>
      _readJsonList(_kWatchHistory, WatchHistoryEntry.fromJson);

  Future<void> saveWatchHistory(List<WatchHistoryEntry> items) =>
      _writeJsonList(
        _kWatchHistory,
        items.take(maxWatchHistory).map((e) => e.toJson()).toList(),
      );

  List<DownloadEntry> getDownloads() =>
      _readJsonList(_kDownloads, DownloadEntry.fromJson);

  Future<void> saveDownloads(List<DownloadEntry> items) =>
      _writeJsonList(_kDownloads, items.map((e) => e.toJson()).toList());

  List<T> _readJsonList<T>(
    String key,
    T Function(Map<String, dynamic> json) fromJson,
  ) {
    final raw = _prefs.getString(key);
    if (raw == null || raw.isEmpty) return [];
    try {
      final decoded = jsonDecode(raw);
      if (decoded is! List) return [];
      return decoded
          .whereType<Map<String, dynamic>>()
          .map(fromJson)
          .toList();
    } catch (_) {
      return [];
    }
  }

  Future<void> _writeJsonList(
    String key,
    List<Map<String, dynamic>> items,
  ) =>
      _prefs.setString(key, jsonEncode(items));
}

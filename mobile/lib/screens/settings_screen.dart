import 'package:material_ui/material_ui.dart';

import '../state/app_state.dart';
import '../theme/app_theme.dart';

class SettingsScreen extends StatelessWidget {
  const SettingsScreen({super.key, required this.appState});

  final AppState appState;

  @override
  Widget build(BuildContext context) {
    final cfg = appState.configService.activeConfig;

    return ListView(
      padding: const EdgeInsets.fromLTRB(16, 14, 16, 28),
      children: [
        const Text(
          'Settings',
          style: TextStyle(
            fontSize: 26,
            fontWeight: FontWeight.w800,
            letterSpacing: -0.5,
            color: MyTorrentColors.textPrimary,
          ),
        ),
        const SizedBox(height: 14),

        _card(
          title: 'Provider Catalog (OTA)',
          child: Column(
            crossAxisAlignment: CrossAxisAlignment.start,
            children: [
              Text(
                'Active providers.json v${cfg.version} • ${cfg.providers.length} sources • ${cfg.allTrackers.length} public trackers',
                style: const TextStyle(
                  fontSize: 12.5,
                  color: MyTorrentColors.textBody,
                ),
              ),
              if (appState.otaStatusMessage != null) ...[
                const SizedBox(height: 6),
                Text(
                  appState.otaStatusMessage!,
                  style: const TextStyle(
                    fontSize: 12,
                    color: MyTorrentColors.infoText,
                  ),
                ),
              ],
              const SizedBox(height: 12),
              Row(
                children: [
                  OutlinedButton.icon(
                    onPressed: appState.isCheckingProviders
                        ? null
                        : () => appState.checkForProviderUpdates(),
                    icon: const Icon(Icons.sync_rounded, size: 17),
                    label: const Text('Check Updates'),
                  ),
                  if (appState.configService.hasPendingUpdate) ...[
                    const SizedBox(width: 8),
                    FilledButton(
                      onPressed: appState.applyOtaUpdate,
                      child: const Text('Apply Update'),
                    ),
                  ],
                ],
              ),
            ],
          ),
        ),

        const SizedBox(height: 12),
        _card(
          title: 'Android Torrent & Player Engine',
          child: Column(
            crossAxisAlignment: CrossAxisAlignment.start,
            children: [
              Text(
                appState.torrentEngine.engineName,
                style: const TextStyle(
                  fontSize: 13,
                  fontWeight: FontWeight.w600,
                  color: MyTorrentColors.textPrimary,
                ),
              ),
              const SizedBox(height: 6),
              const Text(
                'v0.1 ships with real 11-source search, IMDb Library, OTA providers.json, and magnet intent handoff. '
                'A MethodChannel stub is wired for future embedded jlibtorrent / gomobile + media_kit (libmpv) playback.',
                style: TextStyle(
                  fontSize: 12,
                  height: 1.4,
                  color: MyTorrentColors.textSecondary,
                ),
              ),
            ],
          ),
        ),

        const SizedBox(height: 12),
        _card(
          title: 'Appearance',
          child: const Text(
            'MyTorrent uses a single dark-only cinema theme matched to Desktop v4.3.0.',
            style: TextStyle(
              fontSize: 12.5,
              color: MyTorrentColors.textSecondary,
            ),
          ),
        ),

        const SizedBox(height: 12),
        _card(
          title: 'History & Data',
          child: Row(
            children: [
              Expanded(
                child: Text(
                  'Clears recent search terms & IMDb search seeds used for recommendations.',
                  style: TextStyle(
                    fontSize: 12,
                    color: MyTorrentColors.textSecondary,
                  ),
                ),
              ),
              const SizedBox(width: 10),
              OutlinedButton(
                onPressed: () async {
                  await appState.clearHistory();
                  if (!context.mounted) return;
                  ScaffoldMessenger.of(context).showSnackBar(
                    const SnackBar(content: Text('Search history cleared.')),
                  );
                },
                child: const Text('Clear'),
              ),
            ],
          ),
        ),

        const SizedBox(height: 12),
        _card(
          title: 'Legal Advisory',
          child: const Text(
            'MyTorrent is developed strictly for legal, open-source, and public-domain P2P transfers. '
            'No media files or torrents are hosted, stored, or cached by this app.',
            style: TextStyle(
              fontSize: 12,
              height: 1.4,
              color: MyTorrentColors.textSecondary,
            ),
          ),
        ),
      ],
    );
  }

  Widget _card({required String title, required Widget child}) {
    return Container(
      padding: const EdgeInsets.all(16),
      decoration: BoxDecoration(
        color: MyTorrentColors.surface,
        borderRadius: BorderRadius.circular(MyTorrentRadii.md),
        border: Border.all(color: MyTorrentColors.borderSubtle),
      ),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Text(
            title,
            style: const TextStyle(
              fontSize: 14,
              fontWeight: FontWeight.w700,
              color: MyTorrentColors.textPrimary,
            ),
          ),
          const SizedBox(height: 8),
          child,
        ],
      ),
    );
  }
}

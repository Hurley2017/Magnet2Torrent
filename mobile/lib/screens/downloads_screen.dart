import 'package:material_ui/material_ui.dart';
import 'package:flutter/services.dart';

import '../models/torrent_models.dart';
import '../state/app_state.dart';
import '../theme/app_theme.dart';

class DownloadsScreen extends StatelessWidget {
  const DownloadsScreen({super.key, required this.appState});

  final AppState appState;

  Future<void> _showAddMagnetDialog(BuildContext context) async {
    final magnetCtrl = TextEditingController();
    final titleCtrl = TextEditingController();
    final ok = await showDialog<bool>(
      context: context,
      builder: (ctx) => AlertDialog(
        title: const Text('Add Magnet Link'),
        content: Column(
          mainAxisSize: MainAxisSize.min,
          children: [
            TextField(
              controller: magnetCtrl,
              maxLines: 3,
              decoration: const InputDecoration(
                hintText: 'magnet:?xt=urn:btih:...',
                labelText: 'Magnet URI',
              ),
            ),
            const SizedBox(height: 10),
            TextField(
              controller: titleCtrl,
              decoration: const InputDecoration(
                hintText: 'Optional display title',
                labelText: 'Title',
              ),
            ),
          ],
        ),
        actions: [
          TextButton(
            onPressed: () => Navigator.of(ctx).pop(false),
            child: const Text('Cancel'),
          ),
          FilledButton(
            onPressed: () => Navigator.of(ctx).pop(true),
            child: const Text('Add'),
          ),
        ],
      ),
    );

    if (ok == true && context.mounted) {
      final launched = await appState.addDirectMagnet(
        magnetCtrl.text,
        title: titleCtrl.text,
      );
      if (!context.mounted) return;
      ScaffoldMessenger.of(context).showSnackBar(
        SnackBar(
          content: Text(
            launched
                ? 'Opened magnet URI in torrent client.'
                : 'Added to local queue (no magnet handler found).',
          ),
        ),
      );
    }
    magnetCtrl.dispose();
    titleCtrl.dispose();
  }

  @override
  Widget build(BuildContext context) {
    final items = appState.filteredDownloads;

    return Scaffold(
      backgroundColor: Colors.transparent,
      floatingActionButton: FloatingActionButton.extended(
        backgroundColor: MyTorrentColors.accent,
        foregroundColor: Colors.white,
        onPressed: () => _showAddMagnetDialog(context),
        icon: const Icon(Icons.add_link_rounded),
        label: const Text('Add Magnet'),
      ),
      body: ListView(
        padding: const EdgeInsets.fromLTRB(16, 14, 16, 92),
        children: [
          Row(
            children: [
              const Expanded(
                child: Text(
                  'Downloads',
                  style: TextStyle(
                    fontSize: 26,
                    fontWeight: FontWeight.w800,
                    letterSpacing: -0.5,
                    color: MyTorrentColors.textPrimary,
                  ),
                ),
              ),
              if (appState.downloads.isNotEmpty)
                TextButton(
                  onPressed: appState.clearDownloads,
                  child: const Text('Clear All'),
                ),
            ],
          ),
          const SizedBox(height: 10),
          Container(
            padding: const EdgeInsets.all(12),
            decoration: BoxDecoration(
              color: MyTorrentColors.infoSoft,
              borderRadius: BorderRadius.circular(MyTorrentRadii.md),
              border: Border.all(color: MyTorrentColors.infoBorder),
            ),
            child: Row(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                const Icon(
                  Icons.info_outline_rounded,
                  size: 18,
                  color: MyTorrentColors.infoText,
                ),
                const SizedBox(width: 8),
                Expanded(
                  child: Text(
                    'Active engine: ${appState.torrentEngine.engineName}. '
                    'Tap any item to re-open in your Android torrent client or copy its magnet link. '
                    'Embedded jlibtorrent/gomobile + media_kit streaming hooks live in lib/services/torrent_engine.dart.',
                    style: const TextStyle(
                      fontSize: 11.5,
                      height: 1.35,
                      color: MyTorrentColors.textBody,
                    ),
                  ),
                ),
              ],
            ),
          ),
          const SizedBox(height: 12),
          SingleChildScrollView(
            scrollDirection: Axis.horizontal,
            child: Row(
              children: [
                for (final f in ['All', 'HandedOff', 'Queued', 'Completed']) ...[
                  ChoiceChip(
                    label: Text(f == 'HandedOff' ? 'Handed Off' : f),
                    selected: appState.downloadFilter == f,
                    selectedColor: MyTorrentColors.accentSoft,
                    onSelected: (_) => appState.setDownloadFilter(f),
                  ),
                  const SizedBox(width: 6),
                ],
              ],
            ),
          ),
          const SizedBox(height: 12),
          if (items.isEmpty)
            Container(
              padding: const EdgeInsets.all(28),
              decoration: BoxDecoration(
                color: MyTorrentColors.surface,
                borderRadius: BorderRadius.circular(MyTorrentRadii.md),
                border: Border.all(color: MyTorrentColors.borderSubtle),
              ),
              child: const Column(
                children: [
                  Icon(
                    Icons.download_done_rounded,
                    size: 32,
                    color: MyTorrentColors.textMuted,
                  ),
                  SizedBox(height: 8),
                  Text(
                    'No downloads or magnet handoffs yet.',
                    style: TextStyle(color: MyTorrentColors.textSecondary),
                  ),
                ],
              ),
            )
          else
            ...items.map((d) {
              final badgeColor = switch (d.status) {
                DownloadStatus.handedOff => MyTorrentColors.successText,
                DownloadStatus.completed => MyTorrentColors.infoText,
                DownloadStatus.queued => MyTorrentColors.warningText,
                DownloadStatus.failed => MyTorrentColors.dangerText,
              };
              final badgeLabel = switch (d.status) {
                DownloadStatus.handedOff => 'HANDED OFF',
                DownloadStatus.completed => 'COMPLETED',
                DownloadStatus.queued => 'QUEUED',
                DownloadStatus.failed => 'FAILED',
              };
              return Container(
                margin: const EdgeInsets.only(bottom: 10),
                padding: const EdgeInsets.all(12),
                decoration: BoxDecoration(
                  color: MyTorrentColors.surface,
                  borderRadius: BorderRadius.circular(MyTorrentRadii.md),
                  border: Border.all(color: MyTorrentColors.borderSubtle),
                ),
                child: Column(
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    Row(
                      children: [
                        Container(
                          padding: const EdgeInsets.symmetric(
                            horizontal: 6,
                            vertical: 2,
                          ),
                          decoration: BoxDecoration(
                            color: MyTorrentColors.surfaceElevated,
                            borderRadius: BorderRadius.circular(4),
                          ),
                          child: Text(
                            badgeLabel,
                            style: TextStyle(
                              fontSize: 9.5,
                              fontWeight: FontWeight.w800,
                              color: badgeColor,
                            ),
                          ),
                        ),
                        const SizedBox(width: 6),
                        Text(
                          d.isStreamRequest ? 'STREAM' : 'DOWNLOAD',
                          style: const TextStyle(
                            fontSize: 10,
                            fontWeight: FontWeight.w700,
                            color: MyTorrentColors.textMuted,
                          ),
                        ),
                        const Spacer(),
                        Text(
                          d.sizeLabel,
                          style: const TextStyle(
                            fontSize: 11,
                            color: MyTorrentColors.textSecondary,
                          ),
                        ),
                      ],
                    ),
                    const SizedBox(height: 6),
                    Text(
                      d.title,
                      maxLines: 2,
                      overflow: TextOverflow.ellipsis,
                      style: const TextStyle(
                        fontSize: 13,
                        fontWeight: FontWeight.w600,
                        color: MyTorrentColors.textPrimary,
                      ),
                    ),
                    const SizedBox(height: 4),
                    Text(
                      '${d.provider} • ${d.seeds} seeds',
                      style: const TextStyle(
                        fontSize: 11,
                        color: MyTorrentColors.textMuted,
                      ),
                    ),
                    const SizedBox(height: 8),
                    Row(
                      children: [
                        TextButton.icon(
                          onPressed: () => appState.torrentEngine.startDownload(
                            magnetUri: d.magnetUri,
                            title: d.title,
                          ),
                          icon: const Icon(Icons.open_in_new_rounded, size: 16),
                          label: const Text('Open Client'),
                        ),
                        TextButton.icon(
                          onPressed: () async {
                            await Clipboard.setData(
                              ClipboardData(text: d.magnetUri),
                            );
                            if (!context.mounted) return;
                            ScaffoldMessenger.of(context).showSnackBar(
                              const SnackBar(
                                content: Text('Magnet copied.'),
                              ),
                            );
                          },
                          icon: const Icon(Icons.copy_rounded, size: 16),
                          label: const Text('Copy'),
                        ),
                        const Spacer(),
                        IconButton(
                          onPressed: () => appState.removeDownload(d.id),
                          icon: const Icon(
                            Icons.delete_outline_rounded,
                            size: 18,
                            color: MyTorrentColors.textMuted,
                          ),
                        ),
                      ],
                    ),
                  ],
                ),
              );
            }),
        ],
      ),
    );
  }
}

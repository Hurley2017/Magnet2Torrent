import 'package:material_ui/material_ui.dart';
import 'package:flutter/services.dart';

import '../models/torrent_models.dart';
import '../state/app_state.dart';
import '../theme/app_theme.dart';
import 'procedural_poster.dart';

Future<void> showTitleDetailSheet(
  BuildContext context, {
  required AppState appState,
  required LibraryItem initialItem,
}) {
  return showModalBottomSheet<void>(
    context: context,
    isScrollControlled: true,
    useSafeArea: true,
    builder: (_) => DraggableScrollableSheet(
      initialChildSize: 0.86,
      minChildSize: 0.5,
      maxChildSize: 0.96,
      expand: false,
      builder: (_, scrollController) => _TitleDetailSheetBody(
        appState: appState,
        initialItem: initialItem,
        scrollController: scrollController,
      ),
    ),
  );
}

class _TitleDetailSheetBody extends StatefulWidget {
  const _TitleDetailSheetBody({
    required this.appState,
    required this.initialItem,
    required this.scrollController,
  });

  final AppState appState;
  final LibraryItem initialItem;
  final ScrollController scrollController;

  @override
  State<_TitleDetailSheetBody> createState() => _TitleDetailSheetBodyState();
}

class _TitleDetailSheetBodyState extends State<_TitleDetailSheetBody> {
  late LibraryItem _item;
  bool _loadingDetails = true;
  bool _loadingTorrents = true;
  String? _error;
  List<StreamQualityCandidate> _candidates = [];

  int? _selectedSeason;
  int? _selectedEpisode;

  @override
  void initState() {
    super.initState();
    _item = widget.initialItem;
    _load();
  }

  Future<void> _load() async {
    setState(() {
      _loadingDetails = true;
      _loadingTorrents = true;
      _error = null;
    });

    try {
      final detailed = await widget.appState.libraryService.getItemDetails(_item);
      if (!mounted) return;
      _item = detailed;
      final epPref =
          widget.appState.libraryService.resolvePreferredEpisode(detailed);
      if (epPref != null) {
        _selectedSeason = epPref.$1;
        _selectedEpisode = epPref.$2;
      }
      setState(() => _loadingDetails = false);
      await _loadTorrents();
    } catch (e) {
      if (!mounted) return;
      setState(() {
        _loadingDetails = false;
        _loadingTorrents = false;
        _error = e.toString();
      });
    }
  }

  Future<void> _loadTorrents() async {
    setState(() {
      _loadingTorrents = true;
      _error = null;
    });
    try {
      final list = await widget.appState.libraryService.resolveEligibleTorrents(
        _item,
        season: _selectedSeason,
        episode: _selectedEpisode,
      );
      if (!mounted) return;
      setState(() {
        _candidates = list;
        _loadingTorrents = false;
      });
    } catch (e) {
      if (!mounted) return;
      setState(() {
        _loadingTorrents = false;
        _error = e.toString();
      });
    }
  }

  List<int> get _seasons =>
      _item.episodes.map((e) => e.season).where((s) => s > 0).toSet().toList()
        ..sort();

  List<LibraryEpisodeInfo> get _episodesForSeason => _item.episodes
      .where((e) => e.season == (_selectedSeason ?? 1))
      .toList();

  Future<void> _runAction(TorrentResult torrent, {required bool isStream}) async {
    final messenger = ScaffoldMessenger.of(context);
    try {
      final matches = _episodesForSeason
          .where((e) => e.episode == _selectedEpisode);
      final ep = matches.isNotEmpty ? matches.first : null;
      final launched = await widget.appState.triggerTorrentAction(
        torrent: torrent,
        isStream: isStream,
        mediaItem: _item,
        season: _selectedSeason,
        episode: _selectedEpisode,
        episodeTitle: ep?.title,
      );
      if (!mounted) return;
      messenger.showSnackBar(
        SnackBar(
          content: Text(
            launched
                ? '${isStream ? "Streaming" : "Download"} handed off to torrent client.'
                : 'Saved to queue. Install a magnet-capable client (e.g. LibreTorrent/Flud) or copy the magnet link.',
          ),
        ),
      );
    } catch (e) {
      if (!mounted) return;
      messenger.showSnackBar(SnackBar(content: Text('Action failed: $e')));
    }
  }

  Future<void> _copyMagnet(TorrentResult torrent) async {
    final messenger = ScaffoldMessenger.of(context);
    try {
      final magnet = await widget.appState.searchService.resolveMagnetLink(torrent);
      await Clipboard.setData(ClipboardData(text: magnet));
      messenger.showSnackBar(
        const SnackBar(content: Text('Magnet link copied to clipboard.')),
      );
    } catch (e) {
      messenger.showSnackBar(SnackBar(content: Text('Copy failed: $e')));
    }
  }

  @override
  Widget build(BuildContext context) {
    return ListView(
      controller: widget.scrollController,
      padding: const EdgeInsets.fromLTRB(16, 4, 16, 28),
      children: [
        // Header row with poster + metadata
        Row(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            SizedBox(
              width: 102,
              child: AspectRatio(
                aspectRatio: 2 / 3,
                child: ClipRRect(
                  borderRadius: BorderRadius.circular(MyTorrentRadii.md),
                  child: NetworkOrProceduralPoster(
                    url: _item.poster,
                    title: _item.name,
                    imdbId: _item.imdbId,
                    compact: true,
                  ),
                ),
              ),
            ),
            const SizedBox(width: 14),
            Expanded(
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
                          border: Border.all(
                            color: MyTorrentColors.borderStrong,
                          ),
                        ),
                        child: Text(
                          _item.typeBadge,
                          style: const TextStyle(
                            fontSize: 10,
                            fontWeight: FontWeight.w800,
                            color: MyTorrentColors.textPrimary,
                          ),
                        ),
                      ),
                      if (_item.ratingBadge != null) ...[
                        const SizedBox(width: 6),
                        Container(
                          padding: const EdgeInsets.symmetric(
                            horizontal: 6,
                            vertical: 2,
                          ),
                          decoration: BoxDecoration(
                            color: MyTorrentColors.ratingSoft,
                            borderRadius: BorderRadius.circular(4),
                            border: Border.all(
                              color: MyTorrentColors.ratingBorder,
                            ),
                          ),
                          child: Text(
                            _item.ratingBadge!,
                            style: const TextStyle(
                              fontSize: 10,
                              fontWeight: FontWeight.w800,
                              color: MyTorrentColors.ratingText,
                            ),
                          ),
                        ),
                      ],
                    ],
                  ),
                  const SizedBox(height: 8),
                  Text(
                    _item.name,
                    style: const TextStyle(
                      fontSize: 19,
                      fontWeight: FontWeight.w800,
                      letterSpacing: -0.3,
                      color: MyTorrentColors.textPrimary,
                    ),
                  ),
                  const SizedBox(height: 4),
                  Text(
                    _item.cardMetaLine,
                    style: const TextStyle(
                      fontSize: 12,
                      color: MyTorrentColors.textSecondary,
                    ),
                  ),
                  if (_item.genres.isNotEmpty) ...[
                    const SizedBox(height: 6),
                    Wrap(
                      spacing: 6,
                      runSpacing: 4,
                      children: _item.genres
                          .take(4)
                          .map(
                            (g) => Container(
                              padding: const EdgeInsets.symmetric(
                                horizontal: 7,
                                vertical: 2,
                              ),
                              decoration: BoxDecoration(
                                color: MyTorrentColors.surfaceElevated,
                                borderRadius: BorderRadius.circular(99),
                              ),
                              child: Text(
                                g,
                                style: const TextStyle(
                                  fontSize: 10.5,
                                  color: MyTorrentColors.textBody,
                                ),
                              ),
                            ),
                          )
                          .toList(),
                    ),
                  ],
                  const SizedBox(height: 10),
                  OutlinedButton.icon(
                    onPressed: () async {
                      final saved =
                          await widget.appState.toggleWatchlist(_item);
                      if (!mounted) return;
                      setState(() => _item.isInWatchlist = saved);
                    },
                    icon: Icon(
                      _item.isInWatchlist
                          ? Icons.bookmark
                          : Icons.bookmark_add_outlined,
                      size: 16,
                      color: _item.isInWatchlist
                          ? MyTorrentColors.accentHover
                          : MyTorrentColors.textPrimary,
                    ),
                    label: Text(
                      _item.isInWatchlist
                          ? 'In Watchlist'
                          : 'Add to Watchlist',
                    ),
                    style: OutlinedButton.styleFrom(
                      padding: const EdgeInsets.symmetric(
                        horizontal: 12,
                        vertical: 8,
                      ),
                      minimumSize: const Size(0, 34),
                    ),
                  ),
                ],
              ),
            ),
          ],
        ),
        if (_loadingDetails) ...[
          const SizedBox(height: 12),
          const LinearProgressIndicator(),
        ],
        if ((_item.description ?? '').isNotEmpty) ...[
          const SizedBox(height: 14),
          Text(
            _item.description!,
            style: const TextStyle(
              fontSize: 13,
              height: 1.45,
              color: MyTorrentColors.textBody,
            ),
          ),
        ],
        if (_item.cast.isNotEmpty) ...[
          const SizedBox(height: 10),
          Text(
            'Cast: ${_item.cast.take(5).join(', ')}',
            style: const TextStyle(
              fontSize: 12,
              color: MyTorrentColors.textSecondary,
            ),
          ),
        ],

        // Season / Episode pickers for Series
        if (_item.isSeries && _seasons.isNotEmpty) ...[
          const SizedBox(height: 16),
          Row(
            children: [
              const Text(
                'Episode',
                style: TextStyle(
                  fontSize: 14,
                  fontWeight: FontWeight.w700,
                  color: MyTorrentColors.textPrimary,
                ),
              ),
              const SizedBox(width: 12),
              Expanded(
                child: DropdownButtonFormField<int>(
                  initialValue: _seasons.contains(_selectedSeason)
                      ? _selectedSeason
                      : _seasons.first,
                  decoration: const InputDecoration(
                    labelText: 'Season',
                    contentPadding:
                        EdgeInsets.symmetric(horizontal: 10, vertical: 8),
                  ),
                  items: _seasons
                      .map(
                        (s) => DropdownMenuItem(
                          value: s,
                          child: Text('Season $s'),
                        ),
                      )
                      .toList(),
                  onChanged: (s) {
                    if (s == null) return;
                    setState(() {
                      _selectedSeason = s;
                      final eps = _episodesForSeason;
                      _selectedEpisode = eps.isNotEmpty ? eps.first.episode : 1;
                    });
                    _loadTorrents();
                  },
                ),
              ),
              const SizedBox(width: 10),
              Expanded(
                child: DropdownButtonFormField<int>(
                  initialValue: _episodesForSeason
                          .any((e) => e.episode == _selectedEpisode)
                      ? _selectedEpisode
                      : (_episodesForSeason.isNotEmpty
                          ? _episodesForSeason.first.episode
                          : null),
                  decoration: const InputDecoration(
                    labelText: 'Episode',
                    contentPadding:
                        EdgeInsets.symmetric(horizontal: 10, vertical: 8),
                  ),
                  items: _episodesForSeason
                      .map(
                        (e) => DropdownMenuItem(
                          value: e.episode,
                          child: Text(
                            'E${e.episode.toString().padLeft(2, '0')} ${e.title}',
                            overflow: TextOverflow.ellipsis,
                          ),
                        ),
                      )
                      .toList(),
                  onChanged: (ep) {
                    if (ep == null) return;
                    setState(() => _selectedEpisode = ep);
                    _loadTorrents();
                  },
                ),
              ),
            ],
          ),
        ],

        const SizedBox(height: 18),
        Row(
          children: [
            const Expanded(
              child: Text(
                'Sources (Sorted by Seeders)',
                style: TextStyle(
                  fontSize: 14.5,
                  fontWeight: FontWeight.w700,
                  color: MyTorrentColors.textPrimary,
                ),
              ),
            ),
            TextButton.icon(
              onPressed: _loadingTorrents ? null : _loadTorrents,
              icon: const Icon(Icons.refresh, size: 16),
              label: const Text('Refresh'),
            ),
          ],
        ),
        const SizedBox(height: 6),

        if (_loadingTorrents)
          const Padding(
            padding: EdgeInsets.symmetric(vertical: 28),
            child: Column(
              children: [
                LinearProgressIndicator(),
                SizedBox(height: 10),
                Text(
                  'Searching 11 providers by highest seeder count...',
                  style: TextStyle(
                    fontSize: 12,
                    color: MyTorrentColors.textSecondary,
                  ),
                ),
              ],
            ),
          )
        else if (_error != null)
          Container(
            padding: const EdgeInsets.all(14),
            decoration: BoxDecoration(
              color: MyTorrentColors.dangerSoft,
              borderRadius: BorderRadius.circular(MyTorrentRadii.md),
              border: Border.all(color: MyTorrentColors.dangerBorder),
            ),
            child: Text(
              _error!,
              style: const TextStyle(color: MyTorrentColors.dangerText),
            ),
          )
        else if (_candidates.isEmpty)
          Container(
            padding: const EdgeInsets.all(18),
            decoration: BoxDecoration(
              color: MyTorrentColors.surface,
              borderRadius: BorderRadius.circular(MyTorrentRadii.md),
              border: Border.all(color: MyTorrentColors.borderSubtle),
            ),
            child: Column(
              children: [
                const Text(
                  'No matching exact torrents returned yet.',
                  style: TextStyle(color: MyTorrentColors.textSecondary),
                ),
                const SizedBox(height: 10),
                OutlinedButton.icon(
                  onPressed: () {
                    Navigator.of(context).pop();
                    widget.appState.runSearch(
                      _item.isSeries &&
                              _selectedSeason != null &&
                              _selectedEpisode != null
                          ? '${_item.name} S${_selectedSeason!.toString().padLeft(2, '0')}E${_selectedEpisode!.toString().padLeft(2, '0')}'
                          : _item.name,
                    );
                  },
                  icon: const Icon(Icons.search, size: 16),
                  label: const Text('Open Full Search'),
                ),
              ],
            ),
          )
        else
          ..._candidates.map((cand) {
            final t = cand.result;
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
                      _badge(
                        cand.qualityLabel,
                        MyTorrentColors.accentSoft,
                        MyTorrentColors.accentText,
                      ),
                      const SizedBox(width: 6),
                      _badge(
                        t.provider,
                        MyTorrentColors.surfaceElevated,
                        MyTorrentColors.textBody,
                      ),
                      const Spacer(),
                      Text(
                        '${t.seedsLabel} seeds',
                        style: const TextStyle(
                          fontSize: 12,
                          fontWeight: FontWeight.w800,
                          color: MyTorrentColors.successText,
                        ),
                      ),
                    ],
                  ),
                  const SizedBox(height: 6),
                  Text(
                    t.title,
                    maxLines: 2,
                    overflow: TextOverflow.ellipsis,
                    style: const TextStyle(
                      fontSize: 12.5,
                      fontWeight: FontWeight.w600,
                      color: MyTorrentColors.textPrimary,
                    ),
                  ),
                  const SizedBox(height: 4),
                  Text(
                    '${cand.badgeDetail} • ${t.speedLabel}',
                    style: const TextStyle(
                      fontSize: 11,
                      color: MyTorrentColors.textMuted,
                    ),
                  ),
                  const SizedBox(height: 10),
                  Row(
                    children: [
                      Expanded(
                        child: FilledButton.icon(
                          onPressed: () => _runAction(t, isStream: true),
                          icon: const Icon(Icons.play_arrow_rounded, size: 17),
                          label: const Text('Stream'),
                          style: FilledButton.styleFrom(
                            minimumSize: const Size(0, 36),
                            padding: const EdgeInsets.symmetric(vertical: 8),
                          ),
                        ),
                      ),
                      const SizedBox(width: 8),
                      Expanded(
                        child: OutlinedButton.icon(
                          onPressed: () => _runAction(t, isStream: false),
                          icon: const Icon(Icons.download_rounded, size: 16),
                          label: const Text('Download'),
                          style: OutlinedButton.styleFrom(
                            minimumSize: const Size(0, 36),
                            padding: const EdgeInsets.symmetric(vertical: 8),
                          ),
                        ),
                      ),
                      const SizedBox(width: 4),
                      IconButton(
                        onPressed: () => _copyMagnet(t),
                        tooltip: 'Copy magnet link',
                        icon: const Icon(
                          Icons.copy_rounded,
                          size: 18,
                          color: MyTorrentColors.textSecondary,
                        ),
                      ),
                    ],
                  ),
                ],
              ),
            );
          }),
      ],
    );
  }

  Widget _badge(String text, Color bg, Color fg) {
    return Container(
      padding: const EdgeInsets.symmetric(horizontal: 7, vertical: 2),
      decoration: BoxDecoration(
        color: bg,
        borderRadius: BorderRadius.circular(4),
      ),
      child: Text(
        text,
        style: TextStyle(fontSize: 10, fontWeight: FontWeight.w800, color: fg),
      ),
    );
  }
}

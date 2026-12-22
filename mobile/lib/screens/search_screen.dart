import 'package:material_ui/material_ui.dart';
import 'package:flutter/services.dart';

import '../models/torrent_models.dart';
import '../state/app_state.dart';
import '../theme/app_theme.dart';
import '../widgets/procedural_poster.dart';

class SearchScreen extends StatefulWidget {
  const SearchScreen({super.key, required this.appState});

  final AppState appState;

  @override
  State<SearchScreen> createState() => _SearchScreenState();
}

class _SearchScreenState extends State<SearchScreen> {
  static const List<String> _starterQueries = [
    'Big Buck Bunny',
    'Sintel',
    'Tears of Steel',
    'Ubuntu 24.04',
  ];

  final TextEditingController _queryCtrl = TextEditingController();
  final TextEditingController _kwCtrl = TextEditingController();

  @override
  void dispose() {
    _queryCtrl.dispose();
    _kwCtrl.dispose();
    super.dispose();
  }

  Future<void> _submit([String? preset]) async {
    final q = (preset ?? _queryCtrl.text).trim();
    if (q.isEmpty) return;
    _queryCtrl.text = q;
    FocusScope.of(context).unfocus();
    await widget.appState.runSearch(q);
  }

  Future<void> _action(TorrentResult t, {required bool isStream}) async {
    final messenger = ScaffoldMessenger.of(context);
    try {
      final launched = await widget.appState.triggerTorrentAction(
        torrent: t,
        isStream: isStream,
      );
      messenger.showSnackBar(
        SnackBar(
          content: Text(
            launched
                ? '${isStream ? "Stream" : "Download"} opened in torrent client.'
                : 'Queued — install a magnet handler (e.g. LibreTorrent/Flud) or copy magnet.',
          ),
        ),
      );
    } catch (e) {
      messenger.showSnackBar(SnackBar(content: Text('Failed: $e')));
    }
  }

  Future<void> _copy(TorrentResult t) async {
    final messenger = ScaffoldMessenger.of(context);
    try {
      final magnet = await widget.appState.searchService.resolveMagnetLink(t);
      await Clipboard.setData(ClipboardData(text: magnet));
      messenger.showSnackBar(const SnackBar(content: Text('Magnet copied.')));
    } catch (e) {
      messenger.showSnackBar(SnackBar(content: Text('Copy failed: $e')));
    }
  }

  @override
  Widget build(BuildContext context) {
    final s = widget.appState;
    final results = s.filteredSearchResults;
    final providers = s.liveResults.map((r) => r.provider).toSet().toList()
      ..sort();

    return ListView(
      padding: const EdgeInsets.fromLTRB(16, 14, 16, 28),
      children: [
        const Text(
          'Search',
          style: TextStyle(
            fontSize: 26,
            fontWeight: FontWeight.w800,
            letterSpacing: -0.5,
            color: MyTorrentColors.textPrimary,
          ),
        ),
        const SizedBox(height: 12),
        Row(
          children: [
            Expanded(
              child: TextField(
                controller: _queryCtrl,
                textInputAction: TextInputAction.search,
                onSubmitted: (_) => _submit(),
                decoration: InputDecoration(
                  hintText: 'Search 11 public torrent sources...',
                  prefixIcon: const Icon(
                    Icons.search,
                    size: 20,
                    color: MyTorrentColors.textMuted,
                  ),
                  suffixIcon: _queryCtrl.text.isNotEmpty
                      ? IconButton(
                          icon: const Icon(Icons.close, size: 18),
                          onPressed: () {
                            _queryCtrl.clear();
                            setState(() {});
                          },
                        )
                      : null,
                ),
                onChanged: (_) => setState(() {}),
              ),
            ),
            const SizedBox(width: 8),
            FilledButton(
              onPressed: s.isSearching ? null : _submit,
              style: FilledButton.styleFrom(minimumSize: const Size(0, 48)),
              child: const Text('Go'),
            ),
          ],
        ),

        if (s.isSearching) ...[
          const SizedBox(height: 10),
          const LinearProgressIndicator(),
        ],

        if (s.liveProviderStats.isNotEmpty) ...[
          const SizedBox(height: 12),
          SingleChildScrollView(
            scrollDirection: Axis.horizontal,
            child: Row(
              children: s.liveProviderStats.map((st) {
                final ok = st.status == 'ok';
                final color = ok
                    ? MyTorrentColors.successText
                    : (st.status == 'empty'
                        ? MyTorrentColors.textMuted
                        : MyTorrentColors.warningText);
                return Padding(
                  padding: const EdgeInsets.only(right: 6),
                  child: ActionChip(
                    label: Text(
                      '${st.name} (${st.count})',
                      style: TextStyle(fontSize: 11, color: color),
                    ),
                    backgroundColor: s.filterProvider == st.name
                        ? MyTorrentColors.accentSoft
                        : MyTorrentColors.surface,
                    side: BorderSide(
                      color: s.filterProvider == st.name
                          ? MyTorrentColors.accent
                          : MyTorrentColors.borderSubtle,
                    ),
                    onPressed: () => s.updateSearchFilters(
                      provider:
                          s.filterProvider == st.name ? 'All' : st.name,
                    ),
                  ),
                );
              }).toList(),
            ),
          ),
        ],

        if (s.liveMedia != null) ...[
          const SizedBox(height: 12),
          _dossierCard(s.liveMedia!),
        ],

        if (s.searchError != null) ...[
          const SizedBox(height: 12),
          Container(
            padding: const EdgeInsets.all(12),
            decoration: BoxDecoration(
              color: MyTorrentColors.dangerSoft,
              borderRadius: BorderRadius.circular(MyTorrentRadii.md),
              border: Border.all(color: MyTorrentColors.dangerBorder),
            ),
            child: Text(
              s.searchError!,
              style: const TextStyle(color: MyTorrentColors.dangerText),
            ),
          ),
        ],

        if (!s.isSearching && s.liveResults.isEmpty && s.lastSearchQuery.isEmpty) ...[
          const SizedBox(height: 22),
          const Text(
            'Public-Domain & Open-Source Starters',
            style: TextStyle(
              fontSize: 12,
              fontWeight: FontWeight.w700,
              color: MyTorrentColors.textSecondary,
            ),
          ),
          const SizedBox(height: 10),
          Wrap(
            spacing: 8,
            runSpacing: 8,
            children: _starterQueries
                .map(
                  (q) => ActionChip(
                    label: Text(q),
                    backgroundColor: MyTorrentColors.surface,
                    side: const BorderSide(color: MyTorrentColors.borderSubtle),
                    onPressed: () => _submit(q),
                  ),
                )
                .toList(),
          ),
          const SizedBox(height: 20),
          Container(
            padding: const EdgeInsets.all(14),
            decoration: BoxDecoration(
              color: MyTorrentColors.surface,
              borderRadius: BorderRadius.circular(MyTorrentRadii.md),
              border: Border.all(color: MyTorrentColors.borderSubtle),
            ),
            child: Text(
              'Active catalog: ${s.configService.activeConfig.providers.length} providers '
              '(v${s.configService.activeConfig.version}) — powered by shared OTA providers.json.',
              style: const TextStyle(
                fontSize: 12,
                color: MyTorrentColors.textSecondary,
              ),
            ),
          ),
        ],

        if (s.liveResults.isNotEmpty) ...[
          const SizedBox(height: 12),
          SingleChildScrollView(
            scrollDirection: Axis.horizontal,
            child: Row(
              children: [
                FilterChip(
                  label: const Text('Exact Only'),
                  selected: s.filterExactOnly,
                  selectedColor: MyTorrentColors.accentSoft,
                  onSelected: (v) => s.updateSearchFilters(exactOnly: v),
                ),
                const SizedBox(width: 6),
                for (final q in ['All', '4K', '1080p', '720p']) ...[
                  ChoiceChip(
                    label: Text(q),
                    selected: s.filterQuality == q,
                    selectedColor: MyTorrentColors.accentSoft,
                    onSelected: (_) => s.updateSearchFilters(quality: q),
                  ),
                  const SizedBox(width: 6),
                ],
                DropdownButton<SearchSortMode>(
                  value: s.sortMode,
                  underline: const SizedBox.shrink(),
                  dropdownColor: MyTorrentColors.surfaceElevated,
                  style: const TextStyle(
                    fontSize: 12,
                    color: MyTorrentColors.textPrimary,
                  ),
                  items: const [
                    DropdownMenuItem(
                      value: SearchSortMode.bestMatch,
                      child: Text('Sort: Best Match'),
                    ),
                    DropdownMenuItem(
                      value: SearchSortMode.seeds,
                      child: Text('Sort: Seeds'),
                    ),
                    DropdownMenuItem(
                      value: SearchSortMode.size,
                      child: Text('Sort: Size'),
                    ),
                    DropdownMenuItem(
                      value: SearchSortMode.speed,
                      child: Text('Sort: Speed'),
                    ),
                  ],
                  onChanged: (m) {
                    if (m != null) s.updateSearchFilters(sort: m);
                  },
                ),
              ],
            ),
          ),
          const SizedBox(height: 8),
          Row(
            children: [
              Expanded(
                child: TextField(
                  controller: _kwCtrl,
                  onChanged: (v) => s.updateSearchFilters(keyword: v),
                  decoration: const InputDecoration(
                    hintText: 'Filter results by keyword...',
                    isDense: true,
                    contentPadding:
                        EdgeInsets.symmetric(horizontal: 12, vertical: 10),
                  ),
                ),
              ),
              if (providers.length > 1 && s.filterProvider != 'All') ...[
                const SizedBox(width: 8),
                TextButton(
                  onPressed: () => s.updateSearchFilters(provider: 'All'),
                  child: const Text('Clear Provider'),
                ),
              ],
            ],
          ),
          const SizedBox(height: 10),
          Text(
            '${results.length} of ${s.liveResults.length} results',
            style: const TextStyle(
              fontSize: 11.5,
              color: MyTorrentColors.textMuted,
            ),
          ),
          const SizedBox(height: 8),
          ...results.map(_resultCard),
        ],
      ],
    );
  }

  Widget _dossierCard(MediaMetadata media) {
    return Container(
      padding: const EdgeInsets.all(12),
      decoration: BoxDecoration(
        color: MyTorrentColors.surface,
        borderRadius: BorderRadius.circular(MyTorrentRadii.md),
        border: Border.all(color: MyTorrentColors.borderSubtle),
      ),
      child: Row(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          SizedBox(
            width: 66,
            child: AspectRatio(
              aspectRatio: 2 / 3,
              child: ClipRRect(
                borderRadius: BorderRadius.circular(MyTorrentRadii.sm),
                child: NetworkOrProceduralPoster(
                  url: media.poster,
                  title: media.name,
                  imdbId: media.imdbId,
                  compact: true,
                ),
              ),
            ),
          ),
          const SizedBox(width: 12),
          Expanded(
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Text(
                  media.name,
                  style: const TextStyle(
                    fontSize: 15,
                    fontWeight: FontWeight.w700,
                    color: MyTorrentColors.textPrimary,
                  ),
                ),
                const SizedBox(height: 3),
                Text(
                  [
                    media.type.toUpperCase(),
                    if ((media.year ?? '').isNotEmpty) media.year!,
                    if ((media.rating ?? '').isNotEmpty) '★ ${media.rating}',
                    if ((media.runtime ?? '').isNotEmpty) media.runtime!,
                  ].join(' • '),
                  style: const TextStyle(
                    fontSize: 11.5,
                    color: MyTorrentColors.textSecondary,
                  ),
                ),
                if ((media.description ?? '').isNotEmpty) ...[
                  const SizedBox(height: 5),
                  Text(
                    media.description!,
                    maxLines: 3,
                    overflow: TextOverflow.ellipsis,
                    style: const TextStyle(
                      fontSize: 12,
                      color: MyTorrentColors.textBody,
                    ),
                  ),
                ],
              ],
            ),
          ),
        ],
      ),
    );
  }

  Widget _resultCard(TorrentResult t) {
    final tierColor = switch (t.speedTier) {
      TorrentSpeedTier.fast => MyTorrentColors.successText,
      TorrentSpeedTier.moderate => MyTorrentColors.warningText,
      TorrentSpeedTier.slow => MyTorrentColors.textMuted,
    };

    return Container(
      margin: const EdgeInsets.only(bottom: 10),
      padding: const EdgeInsets.all(12),
      decoration: BoxDecoration(
        color: MyTorrentColors.surface,
        borderRadius: BorderRadius.circular(MyTorrentRadii.md),
        border: Border.all(
          color: t.isExactMatch
              ? MyTorrentColors.accent.withValues(alpha: 0.45)
              : MyTorrentColors.borderSubtle,
        ),
      ),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Row(
            children: [
              _chip(
                t.provider,
                MyTorrentColors.surfaceElevated,
                MyTorrentColors.textBody,
              ),
              const SizedBox(width: 5),
              _chip(
                t.qualityBadge,
                MyTorrentColors.accentSoft,
                MyTorrentColors.accentText,
              ),
              if (t.isExactMatch) ...[
                const SizedBox(width: 5),
                _chip(
                  'EXACT',
                  MyTorrentColors.infoSoft,
                  MyTorrentColors.infoText,
                ),
              ],
              const Spacer(),
              Text(
                '${t.seedsLabel} S / ${t.peers} L',
                style: TextStyle(
                  fontSize: 11.5,
                  fontWeight: FontWeight.w700,
                  color: tierColor,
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
              fontSize: 13,
              fontWeight: FontWeight.w600,
              color: MyTorrentColors.textPrimary,
            ),
          ),
          const SizedBox(height: 4),
          Text(
            '${t.sizeLabel} • ${t.speedLabel}'
            '${t.timeLabel.isNotEmpty ? " • ${t.timeLabel}" : ""}',
            style: const TextStyle(
              fontSize: 11,
              color: MyTorrentColors.textMuted,
            ),
          ),
          const SizedBox(height: 10),
          Row(
            children: [
              if (t.isLikelyStreamable) ...[
                Expanded(
                  child: FilledButton.icon(
                    onPressed: () => _action(t, isStream: true),
                    icon: const Icon(Icons.play_arrow_rounded, size: 17),
                    label: const Text('Stream'),
                    style: FilledButton.styleFrom(
                      minimumSize: const Size(0, 36),
                      padding: const EdgeInsets.symmetric(vertical: 8),
                    ),
                  ),
                ),
                const SizedBox(width: 8),
              ],
              Expanded(
                child: OutlinedButton.icon(
                  onPressed: () => _action(t, isStream: false),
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
                onPressed: () => _copy(t),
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
  }

  Widget _chip(String label, Color bg, Color fg) {
    return Container(
      padding: const EdgeInsets.symmetric(horizontal: 6, vertical: 2),
      decoration: BoxDecoration(
        color: bg,
        borderRadius: BorderRadius.circular(4),
      ),
      child: Text(
        label,
        style: TextStyle(fontSize: 9.5, fontWeight: FontWeight.w800, color: fg),
      ),
    );
  }
}

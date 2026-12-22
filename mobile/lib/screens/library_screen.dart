import 'package:material_ui/material_ui.dart';

import '../models/torrent_models.dart';
import '../state/app_state.dart';
import '../theme/app_theme.dart';
import '../widgets/poster_card.dart';
import '../widgets/spotlight_banner.dart';
import '../widgets/title_detail_sheet.dart';

class LibraryScreen extends StatefulWidget {
  const LibraryScreen({super.key, required this.appState});

  final AppState appState;

  @override
  State<LibraryScreen> createState() => _LibraryScreenState();
}

class _LibraryScreenState extends State<LibraryScreen> {
  final TextEditingController _searchCtrl = TextEditingController();
  final ScrollController _scrollCtrl = ScrollController();

  @override
  void initState() {
    super.initState();
    _scrollCtrl.addListener(_onScroll);
    if (widget.appState.homeCatalog == null &&
        !widget.appState.isLoadingLibrary &&
        widget.appState.termsAccepted) {
      WidgetsBinding.instance.addPostFrameCallback((_) {
        widget.appState.loadLibraryHome();
      });
    }
  }

  @override
  void dispose() {
    _scrollCtrl.removeListener(_onScroll);
    _scrollCtrl.dispose();
    _searchCtrl.dispose();
    super.dispose();
  }

  void _onScroll() {
    if (!_scrollCtrl.hasClients) return;
    final pos = _scrollCtrl.position;
    if (pos.pixels >= pos.maxScrollExtent - 380) {
      widget.appState.loadMoreLibrary();
    }
  }

  void _openItem(LibraryItem item) {
    showTitleDetailSheet(
      context,
      appState: widget.appState,
      initialItem: item,
    );
  }

  @override
  Widget build(BuildContext context) {
    final s = widget.appState;
    final isSeries = s.libraryFilterSeries;
    final spotlight = s.librarySearchQuery.isEmpty ? s.spotlightItem : null;
    final filteredWatchlist = s.watchlistItems
        .where((w) => isSeries ? w.isSeries : !w.isSeries)
        .toList();
    final filteredContinue = s.continueWatching
        .where((w) => isSeries ? w.isSeries : !w.isSeries)
        .toList();
    final fromSearch = (s.homeCatalog?.fromSearchHistory ?? const [])
        .where((x) => isSeries ? x.isSeries : !x.isSeries)
        .toList();
    final catalogItems = s.activeCatalogItems;

    return RefreshIndicator(
      color: MyTorrentColors.accent,
      backgroundColor: MyTorrentColors.surfaceElevated,
      onRefresh: () => s.loadLibraryHome(forceRefresh: true),
      child: CustomScrollView(
        controller: _scrollCtrl,
        slivers: [
          SliverToBoxAdapter(
            child: Padding(
              padding: const EdgeInsets.fromLTRB(16, 14, 16, 12),
              child: Column(
                crossAxisAlignment: CrossAxisAlignment.start,
                children: [
                  Row(
                    children: [
                      const Expanded(
                        child: Text(
                          'Library',
                          style: TextStyle(
                            fontSize: 26,
                            fontWeight: FontWeight.w800,
                            letterSpacing: -0.5,
                            color: MyTorrentColors.textPrimary,
                          ),
                        ),
                      ),
                      Container(
                        padding: const EdgeInsets.all(3),
                        decoration: BoxDecoration(
                          color: MyTorrentColors.surface,
                          borderRadius:
                              BorderRadius.circular(MyTorrentRadii.md),
                          border: Border.all(
                            color: MyTorrentColors.borderSubtle,
                          ),
                        ),
                        child: Row(
                          mainAxisSize: MainAxisSize.min,
                          children: [
                            _toggleButton(
                              label: 'Movies',
                              icon: Icons.movie_outlined,
                              selected: !isSeries,
                              onTap: () => s.setLibraryFilterSeries(false),
                            ),
                            _toggleButton(
                              label: 'Series',
                              icon: Icons.tv_outlined,
                              selected: isSeries,
                              onTap: () => s.setLibraryFilterSeries(true),
                            ),
                          ],
                        ),
                      ),
                    ],
                  ),
                  const SizedBox(height: 12),
                  TextField(
                    controller: _searchCtrl,
                    textInputAction: TextInputAction.search,
                    onSubmitted: s.searchLibraryCatalog,
                    decoration: InputDecoration(
                      hintText: isSeries
                          ? 'Filter IMDb series catalog...'
                          : 'Filter IMDb movies catalog...',
                      prefixIcon: const Icon(
                        Icons.search,
                        size: 20,
                        color: MyTorrentColors.textMuted,
                      ),
                      suffixIcon: _searchCtrl.text.isNotEmpty ||
                              s.librarySearchQuery.isNotEmpty
                          ? IconButton(
                              icon: const Icon(Icons.close, size: 18),
                              onPressed: () {
                                _searchCtrl.clear();
                                s.searchLibraryCatalog('');
                              },
                            )
                          : null,
                    ),
                    onChanged: (_) => setState(() {}),
                  ),
                ],
              ),
            ),
          ),

          if (s.isLoadingLibrary && catalogItems.isEmpty)
            const SliverFillRemaining(
              hasScrollBody: false,
              child: Center(
                child: Column(
                  mainAxisSize: MainAxisSize.min,
                  children: [
                    SizedBox(
                      width: 180,
                      child: LinearProgressIndicator(),
                    ),
                    SizedBox(height: 12),
                    Text(
                      'Loading IMDb Library...',
                      style: TextStyle(color: MyTorrentColors.textSecondary),
                    ),
                  ],
                ),
              ),
            )
          else ...[
            if (spotlight != null)
              SliverToBoxAdapter(
                child: Padding(
                  padding: const EdgeInsets.fromLTRB(16, 4, 16, 18),
                  child: SpotlightBanner(
                    item: spotlight,
                    onOpenDetails: () => _openItem(spotlight),
                    onToggleWatchlist: () => s.toggleWatchlist(spotlight),
                  ),
                ),
              ),

            if (s.libraryError != null)
              SliverToBoxAdapter(
                child: Container(
                  margin: const EdgeInsets.fromLTRB(16, 0, 16, 14),
                  padding: const EdgeInsets.all(12),
                  decoration: BoxDecoration(
                    color: MyTorrentColors.dangerSoft,
                    borderRadius: BorderRadius.circular(MyTorrentRadii.md),
                    border: Border.all(color: MyTorrentColors.dangerBorder),
                  ),
                  child: Text(
                    'Could not refresh catalog: ${s.libraryError}',
                    style: const TextStyle(color: MyTorrentColors.dangerText),
                  ),
                ),
              ),

            if (s.librarySearchQuery.isEmpty && filteredContinue.isNotEmpty) ...[
              _sectionHeader('Continue Watching'),
              _gridSection(
                filteredContinue
                    .map(
                      (entry) => PosterCard.fromWatchHistory(
                        entry: entry,
                        onTap: () => _openItem(entry.toLibraryItem()),
                        onResume: () => _openItem(entry.toLibraryItem()),
                        onRemove: () => s.removeContinueWatching(entry.key),
                      ),
                    )
                    .toList(),
              ),
            ],

            if (s.librarySearchQuery.isEmpty && filteredWatchlist.isNotEmpty) ...[
              _sectionHeader('Watchlist'),
              _gridSection(
                filteredWatchlist
                    .map(
                      (item) => PosterCard.fromLibraryItem(
                        item: item,
                        onTap: () => _openItem(item),
                        onToggleWatchlist: () => s.toggleWatchlist(item),
                      ),
                    )
                    .toList(),
              ),
            ],

            if (s.librarySearchQuery.isEmpty && fromSearch.isNotEmpty) ...[
              _sectionHeader('Recommended Based on Your Searches'),
              _gridSection(
                fromSearch
                    .map(
                      (item) => PosterCard.fromLibraryItem(
                        item: item,
                        onTap: () => _openItem(item),
                        onToggleWatchlist: () => s.toggleWatchlist(item),
                      ),
                    )
                    .toList(),
              ),
            ],

            _sectionHeader(
              s.librarySearchQuery.isNotEmpty
                  ? 'Results for "${s.librarySearchQuery}"'
                  : (isSeries
                      ? (s.homeCatalog?.seriesShelfTitle ?? 'Recommended Series')
                      : (s.homeCatalog?.moviesShelfTitle ?? 'Recommended Movies')),
            ),

            SliverPadding(
              padding: const EdgeInsets.fromLTRB(16, 0, 16, 16),
              sliver: SliverGrid(
                gridDelegate: const SliverGridDelegateWithMaxCrossAxisExtent(
                  maxCrossAxisExtent: 158,
                  mainAxisSpacing: 14,
                  crossAxisSpacing: 12,
                  childAspectRatio: 0.56,
                ),
                delegate: SliverChildBuilderDelegate(
                  (_, i) {
                    final item = catalogItems[i];
                    return PosterCard.fromLibraryItem(
                      item: item,
                      onTap: () => _openItem(item),
                      onToggleWatchlist: () => s.toggleWatchlist(item),
                    );
                  },
                  childCount: catalogItems.length,
                ),
              ),
            ),

            if (s.isLoadingMoreLibrary)
              const SliverToBoxAdapter(
                child: Padding(
                  padding: EdgeInsets.fromLTRB(16, 0, 16, 24),
                  child: LinearProgressIndicator(),
                ),
              )
            else if (catalogItems.isEmpty)
              const SliverToBoxAdapter(
                child: Padding(
                  padding: EdgeInsets.all(32),
                  child: Center(
                    child: Text(
                      'No titles found. Pull down to refresh.',
                      style: TextStyle(color: MyTorrentColors.textSecondary),
                    ),
                  ),
                ),
              ),
          ],
        ],
      ),
    );
  }

  Widget _toggleButton({
    required String label,
    required IconData icon,
    required bool selected,
    required VoidCallback onTap,
  }) {
    return Material(
      color: selected ? MyTorrentColors.accentSoft : Colors.transparent,
      borderRadius: BorderRadius.circular(MyTorrentRadii.sm),
      child: InkWell(
        onTap: onTap,
        borderRadius: BorderRadius.circular(MyTorrentRadii.sm),
        child: Padding(
          padding: const EdgeInsets.symmetric(horizontal: 10, vertical: 7),
          child: Row(
            mainAxisSize: MainAxisSize.min,
            children: [
              Icon(
                icon,
                size: 14,
                color: selected
                    ? MyTorrentColors.accentHover
                    : MyTorrentColors.textMuted,
              ),
              const SizedBox(width: 5),
              Text(
                label,
                style: TextStyle(
                  fontSize: 12,
                  fontWeight: selected ? FontWeight.w700 : FontWeight.w500,
                  color: selected
                      ? MyTorrentColors.accentText
                      : MyTorrentColors.textSecondary,
                ),
              ),
            ],
          ),
        ),
      ),
    );
  }

  SliverToBoxAdapter _sectionHeader(String title) {
    return SliverToBoxAdapter(
      child: Padding(
        padding: const EdgeInsets.fromLTRB(16, 10, 16, 10),
        child: Text(
          title,
          style: const TextStyle(
            fontSize: 16,
            fontWeight: FontWeight.w700,
            letterSpacing: -0.2,
            color: MyTorrentColors.textPrimary,
          ),
        ),
      ),
    );
  }

  SliverPadding _gridSection(List<Widget> cards) {
    return SliverPadding(
      padding: const EdgeInsets.fromLTRB(16, 0, 16, 14),
      sliver: SliverGrid(
        gridDelegate: const SliverGridDelegateWithMaxCrossAxisExtent(
          maxCrossAxisExtent: 158,
          mainAxisSpacing: 14,
          crossAxisSpacing: 12,
          childAspectRatio: 0.56,
        ),
        delegate: SliverChildBuilderDelegate(
          (_, i) => cards[i],
          childCount: cards.length,
        ),
      ),
    );
  }
}

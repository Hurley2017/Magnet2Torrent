import 'package:material_ui/material_ui.dart';

import '../state/app_state.dart';
import '../theme/app_theme.dart';
import 'downloads_screen.dart';
import 'library_screen.dart';
import 'search_screen.dart';
import 'settings_screen.dart';

class HomeShell extends StatelessWidget {
  const HomeShell({super.key, required this.appState});

  final AppState appState;

  @override
  Widget build(BuildContext context) {
    final screens = [
      LibraryScreen(appState: appState),
      SearchScreen(appState: appState),
      DownloadsScreen(appState: appState),
      SettingsScreen(appState: appState),
    ];

    return Scaffold(
      body: SafeArea(
        bottom: false,
        child: Column(
          children: [
            if (appState.otaBannerMessage != null)
              Container(
                margin: const EdgeInsets.fromLTRB(12, 8, 12, 0),
                padding:
                    const EdgeInsets.symmetric(horizontal: 12, vertical: 9),
                decoration: BoxDecoration(
                  color: MyTorrentColors.infoSoft,
                  borderRadius: BorderRadius.circular(MyTorrentRadii.md),
                  border: Border.all(color: MyTorrentColors.infoBorder),
                ),
                child: Row(
                  children: [
                    const Icon(
                      Icons.system_update_alt_rounded,
                      size: 18,
                      color: MyTorrentColors.infoText,
                    ),
                    const SizedBox(width: 8),
                    Expanded(
                      child: Text(
                        appState.otaBannerMessage!,
                        style: const TextStyle(
                          fontSize: 12,
                          color: MyTorrentColors.textPrimary,
                        ),
                      ),
                    ),
                    TextButton(
                      onPressed: appState.applyOtaUpdate,
                      child: const Text('Update'),
                    ),
                    IconButton(
                      onPressed: appState.dismissOtaBanner,
                      icon: const Icon(Icons.close, size: 16),
                      color: MyTorrentColors.textSecondary,
                      visualDensity: VisualDensity.compact,
                    ),
                  ],
                ),
              ),
            Expanded(
              child: IndexedStack(
                index: appState.currentTab,
                children: screens,
              ),
            ),
          ],
        ),
      ),
      bottomNavigationBar: DecoratedBox(
        decoration: const BoxDecoration(
          border: Border(
            top: BorderSide(color: MyTorrentColors.borderSubtle),
          ),
        ),
        child: NavigationBar(
          selectedIndex: appState.currentTab,
          onDestinationSelected: appState.setTab,
          destinations: const [
            NavigationDestination(
              icon: Icon(Icons.video_library_outlined),
              selectedIcon: Icon(Icons.video_library),
              label: 'Library',
            ),
            NavigationDestination(
              icon: Icon(Icons.search_outlined),
              selectedIcon: Icon(Icons.search),
              label: 'Search',
            ),
            NavigationDestination(
              icon: Icon(Icons.download_outlined),
              selectedIcon: Icon(Icons.download_rounded),
              label: 'Downloads',
            ),
            NavigationDestination(
              icon: Icon(Icons.settings_outlined),
              selectedIcon: Icon(Icons.settings),
              label: 'Settings',
            ),
          ],
        ),
      ),
    );
  }
}

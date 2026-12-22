import 'package:material_ui/material_ui.dart';

import 'screens/home_shell.dart';
import 'services/library_service.dart';
import 'services/provider_config_service.dart';
import 'services/search_service.dart';
import 'services/settings_service.dart';
import 'services/torrent_engine.dart';
import 'state/app_state.dart';
import 'theme/app_theme.dart';
import 'widgets/consent_dialog.dart';

Future<void> main() async {
  WidgetsFlutterBinding.ensureInitialized();

  final settingsService = await SettingsService.create();
  final configService = ProviderConfigService(settingsService: settingsService);
  await configService.initialize();

  final searchService = SearchService(configService: configService);
  final libraryService = LibraryService(
    settingsService: settingsService,
    searchService: searchService,
  );
  final torrentEngine = ExternalIntentTorrentEngine();

  final appState = AppState(
    settingsService: settingsService,
    configService: configService,
    searchService: searchService,
    libraryService: libraryService,
    torrentEngine: torrentEngine,
  )..initialize();

  runApp(MyTorrentApp(appState: appState));
}

class MyTorrentApp extends StatelessWidget {
  const MyTorrentApp({super.key, required this.appState});

  final AppState appState;

  @override
  Widget build(BuildContext context) {
    return ListenableBuilder(
      listenable: appState,
      builder: (_, _) => MaterialApp(
        title: 'MyTorrent',
        debugShowCheckedModeBanner: false,
        theme: MyTorrentTheme.dark,
        themeMode: ThemeMode.dark,
        home: appState.termsAccepted
            ? HomeShell(appState: appState)
            : ConsentScreen(onAccept: appState.acceptTerms),
      ),
    );
  }
}

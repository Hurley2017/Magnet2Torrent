import 'package:material_ui/material_ui.dart';

import '../theme/app_theme.dart';

/// Legal P2P-only consent screen shown before unlocking search & library browsing.
class ConsentScreen extends StatefulWidget {
  const ConsentScreen({super.key, required this.onAccept});

  final Future<void> Function() onAccept;

  @override
  State<ConsentScreen> createState() => _ConsentScreenState();
}

class _ConsentScreenState extends State<ConsentScreen> {
  bool _checked = false;

  @override
  Widget build(BuildContext context) {
    return Scaffold(
      backgroundColor: MyTorrentColors.appBg,
      body: SafeArea(
        child: Center(
          child: SingleChildScrollView(
            padding: const EdgeInsets.all(24),
            child: ConstrainedBox(
              constraints: const BoxConstraints(maxWidth: 460),
              child: Container(
                padding: const EdgeInsets.all(24),
                decoration: BoxDecoration(
                  color: MyTorrentColors.surfaceOverlay,
                  borderRadius: BorderRadius.circular(MyTorrentRadii.lg),
                  border: Border.all(color: MyTorrentColors.glassBorder),
                ),
                child: Column(
                  crossAxisAlignment: CrossAxisAlignment.start,
                  mainAxisSize: MainAxisSize.min,
                  children: [
                    Container(
                      padding: const EdgeInsets.symmetric(
                        horizontal: 8,
                        vertical: 4,
                      ),
                      decoration: BoxDecoration(
                        color: MyTorrentColors.accent,
                        borderRadius: BorderRadius.circular(4),
                      ),
                      child: const Text(
                        'REQUIRED CONSENT',
                        style: TextStyle(
                          fontSize: 10,
                          fontWeight: FontWeight.w800,
                          letterSpacing: 1.1,
                          color: Colors.white,
                        ),
                      ),
                    ),
                    const SizedBox(height: 12),
                    const Text(
                      'Legal P2P Distribution Only',
                      style: TextStyle(
                        fontSize: 22,
                        fontWeight: FontWeight.w800,
                        letterSpacing: -0.4,
                        color: MyTorrentColors.textPrimary,
                      ),
                    ),
                    const SizedBox(height: 16),
                    _termRow(
                      '01',
                      'No Piracy',
                      'Do not search, download, or distribute copyrighted files without explicit authorization.',
                    ),
                    _termRow(
                      '02',
                      'Zero Hosting',
                      'No torrent files or media are hosted, stored, or cached by MyTorrent.',
                    ),
                    _termRow(
                      '03',
                      'User Compliance',
                      'You are solely responsible for complying with applicable laws in your jurisdiction.',
                    ),
                    const SizedBox(height: 12),
                    InkWell(
                      onTap: () => setState(() => _checked = !_checked),
                      borderRadius: BorderRadius.circular(MyTorrentRadii.md),
                      child: Container(
                        padding: const EdgeInsets.all(12),
                        decoration: BoxDecoration(
                          color: MyTorrentColors.surfaceElevated,
                          borderRadius: BorderRadius.circular(MyTorrentRadii.md),
                          border: Border.all(color: MyTorrentColors.borderSubtle),
                        ),
                        child: Row(
                          crossAxisAlignment: CrossAxisAlignment.start,
                          children: [
                            Checkbox(
                              value: _checked,
                              onChanged: (v) =>
                                  setState(() => _checked = v ?? false),
                              activeColor: MyTorrentColors.accent,
                              visualDensity: VisualDensity.compact,
                            ),
                            const Expanded(
                              child: Padding(
                                padding: EdgeInsets.only(top: 6),
                                child: Text(
                                  'I accept the Legal Disclaimer & Terms of Use and confirm I will use MyTorrent strictly for lawful P2P transfers.',
                                  style: TextStyle(
                                    fontSize: 12.5,
                                    height: 1.35,
                                    color: MyTorrentColors.textBody,
                                  ),
                                ),
                              ),
                            ),
                          ],
                        ),
                      ),
                    ),
                    const SizedBox(height: 18),
                    SizedBox(
                      width: double.infinity,
                      child: FilledButton(
                        onPressed: _checked ? widget.onAccept : null,
                        child: const Text('Accept Terms & Continue'),
                      ),
                    ),
                  ],
                ),
              ),
            ),
          ),
        ),
      ),
    );
  }

  Widget _termRow(String num, String title, String text) {
    return Container(
      margin: const EdgeInsets.only(bottom: 10),
      padding: const EdgeInsets.all(12),
      decoration: BoxDecoration(
        color: MyTorrentColors.surface,
        borderRadius: BorderRadius.circular(MyTorrentRadii.sm),
        border: Border.all(color: MyTorrentColors.borderSubtle),
      ),
      child: RichText(
        text: TextSpan(
          style: const TextStyle(
            fontSize: 12.5,
            height: 1.4,
            color: MyTorrentColors.textSecondary,
          ),
          children: [
            TextSpan(
              text: '$num // ',
              style: const TextStyle(
                color: MyTorrentColors.accentHover,
                fontWeight: FontWeight.w800,
              ),
            ),
            TextSpan(
              text: '$title: ',
              style: const TextStyle(
                color: MyTorrentColors.textPrimary,
                fontWeight: FontWeight.w700,
              ),
            ),
            TextSpan(text: text),
          ],
        ),
      ),
    );
  }
}

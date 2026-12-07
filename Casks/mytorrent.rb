cask "mytorrent" do
  arch arm: "osx-arm64", intel: "osx-x64"

  version "4.0.0"
  sha256 arm:   "7a40eac2702868e80704bc47d5533efa20c9368b14ef9b75a6478689f64e962a",
         intel: "e6e44a59f06693289798b489a1522ce1ea6e86541d5cadacaccbaa5b8774c2ae"

  url "https://github.com/Hurley2017/Magnet2Torrent/releases/download/v#{version}/MyTorrent-#{version}-#{arch}.dmg",
      verified: "github.com/Hurley2017/Magnet2Torrent/"
  name "MyTorrent"
  desc "Cross-platform BitTorrent search, GPU video streamer, and download client"
  homepage "https://magnet2torrent-iota.vercel.app/"

  livecheck do
    url :url
    strategy :github_latest
  end

  app "MyTorrent.app"

  zap trash: [
    "~/Library/Application Support/MyTorrent",
    "~/Library/Caches/MyTorrent",
    "~/Library/Preferences/com.mytorrent.desktop.plist",
  ]
end

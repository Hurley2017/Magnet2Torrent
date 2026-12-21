cask "mytorrent" do
  arch arm: "osx-arm64", intel: "osx-x64"

  version "4.3.0"
  sha256 arm:   "9d07ebe49546690c7e4c9b71a8a91a91e24f6da7b4751775c50500c2c66f7f19",
         intel: "55f771a4f960c548e8e5110d55052cfee565f5660f257eac03c93bbc30a16f11"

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

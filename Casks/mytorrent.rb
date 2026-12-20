cask "mytorrent" do
  arch arm: "osx-arm64", intel: "osx-x64"

  version "4.2.0"
  sha256 arm:   "ade65a18c28af6e918a65157df8b506d7263da554f396d4975516f813b10c605",
         intel: "56e547a4774bd0fefe9efc655708814e47f28e84524488d5ff4761514cafd332"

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

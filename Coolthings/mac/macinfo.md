🚀 Install
mkdir -p ~/bin && mv ~/Downloads/macinfo.zsh ~/bin/macinfo && chmod +x ~/bin/macinfo
echo 'export PATH="$HOME/bin:$PATH"' >> ~/.zshrc && source ~/.zshrc

📋 Sections you can pick

You can use a flag or a plain word for each section, for example -s or storage.

Flag	Word	What it shows
-a	all	🧾 Overview, storage, memory, performance, network and battery together
-o	overview	🖥️ macOS version, model, chip, P and E cores, RAM, uptime
-s	storage	💾 Disk volumes with color-coded % used, free space, SSD status, disk health (SMART)
-d [PATH]	du	📁 Largest folders and files in a path (your home folder by default)
-m	memory	🧠 Memory used, broken down like Activity Monitor; memory pressure, swap
-p	perf / cpu	⚡ CPU usage bar, load average, heat throttling status, top processes by CPU and by memory
-n	net	🌐 Network connection, IP addresses, router, DNS check, Wi-Fi name, ping, public IP, data used since startup
-l	ports	🔌 Open (listening) network ports; run with sudo to see every user's
-b	battery	🔋 Charge level, battery health, charge cycles, Low Power Mode
-q	speedtest	🚀 Internet speed test using Apple's built-in tool (macOS 12 or later)
⚙️ Options
Option	What it does
-t N / --top N	Number of rows in process and folder lists (1–100, default 10)
-w [SEC] / --watch	Refreshes the output every few seconds (default 5) until you press Ctrl+C
--no-color	Turns off colors (useful when saving output to a file or log)
-h / --help	Shows help, which also appears when you run it with no arguments
-v / --version	Shows the version
💡 Examples
Command	Result
macinfo	📖 Shows the help
macinfo -a	🧾 Full report
macinfo -smn	💾🧠🌐 Storage, memory and network (single-letter flags can be combined)
macinfo storage network	Same idea using words
macinfo -p -t 15 -w 3	🔥 Live top-15 processes, refreshing every 3 seconds
macinfo -d ~/Library -t 20	📁 The 20 largest items in ~/Library
macinfo -a --no-color > report.txt	📝 Saves a plain-text report

Notes:

📶 On macOS 14.4 and later, the Wi-Fi network name may show as unavailable unless Terminal has Location Services permission.
📁 The first time -d scans protected folders like Desktop or Documents, macOS may ask for access.

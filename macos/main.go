package main

import (
	"bytes"
	"fmt"
	"os"
	"os/exec"
	"path/filepath"
	"sort"
	"strings"
	"unicode"
)

type FormatMode string

const (
	ModePlain    FormatMode = "Plain"    // /Users/name/dir/file.txt
	ModeTilde    FormatMode = "Tilde"    // ~/dir/file.txt
	ModeBacktick FormatMode = "Backtick" // `/Users/name/dir/file.txt`
	ModeAtPrefix FormatMode = "AtPrefix" // @/Users/name/dir/file.txt
	ModeQuoted   FormatMode = "Quoted"   // "/Users/name/dir/file.txt"
)

type AppConfig struct {
	FormatMode FormatMode
	MenuTitle  string
}

func defaultConfig() AppConfig {
	return AppConfig{
		FormatMode: ModePlain,
		MenuTitle:  "复制完整路径",
	}
}

func configFilePath() string {
	home, err := os.UserHomeDir()
	if err != nil || home == "" {
		return "/tmp/copypathforai_config.ini"
	}
	return filepath.Join(home, ".config", "copypathforai", "config.ini")
}

func workflowDirPath(menuTitle string) string {
	title := strings.TrimSpace(menuTitle)
	if title == "" {
		title = "复制完整路径"
	}
	home, _ := os.UserHomeDir()
	return filepath.Join(home, "Library", "Services", title+".workflow")
}

func loadConfig() AppConfig {
	cfg := defaultConfig()
	data, err := os.ReadFile(configFilePath())
	if err != nil {
		return cfg
	}
	lines := strings.Split(string(data), "\n")
	for _, raw := range lines {
		line := strings.TrimSpace(raw)
		if line == "" || strings.HasPrefix(line, "#") || strings.HasPrefix(line, ";") {
			continue
		}
		idx := strings.IndexByte(line, '=')
		if idx <= 0 {
			continue
		}
		k := strings.TrimSpace(line[:idx])
		v := strings.TrimSpace(line[idx+1:])
		switch strings.ToLower(k) {
		case "formatmode":
			switch strings.ToLower(v) {
			case "tilde", "forwardslash":
				cfg.FormatMode = ModeTilde
			case "backtick":
				cfg.FormatMode = ModeBacktick
			case "atprefix":
				cfg.FormatMode = ModeAtPrefix
			case "quoted":
				cfg.FormatMode = ModeQuoted
			default:
				cfg.FormatMode = ModePlain
			}
		case "menutitle":
			if v != "" {
				cfg.MenuTitle = v
			}
		}
	}
	return cfg
}

func (c AppConfig) save() error {
	p := configFilePath()
	if err := os.MkdirAll(filepath.Dir(p), 0755); err != nil {
		return err
	}
	title := strings.TrimSpace(c.MenuTitle)
	if title == "" {
		title = "复制完整路径"
	}
	content := fmt.Sprintf("# CopyPathForAI macOS 配置文件\nFormatMode=%s\nMenuTitle=%s\n", c.FormatMode, title)
	return os.WriteFile(p, []byte(content), 0644)
}

func (c AppConfig) formatSingle(raw string) string {
	p := strings.TrimSpace(raw)
	if p == "" {
		return ""
	}
	switch c.FormatMode {
	case ModeTilde:
		home, err := os.UserHomeDir()
		if err == nil && home != "" && strings.HasPrefix(p, home) {
			rest := p[len(home):]
			if rest == "" {
				return "~"
			}
			if strings.HasPrefix(rest, "/") {
				return "~" + rest
			}
		}
		return p
	case ModeBacktick:
		return "`" + p + "`"
	case ModeAtPrefix:
		if strings.ContainsRune(p, ' ') {
			return `@"` + p + `"`
		}
		return "@" + p
	case ModeQuoted:
		return `"` + p + `"`
	default:
		return p
	}
}

func (c AppConfig) formatPaths(paths []string) string {
	out := make([]string, 0, len(paths))
	for _, p := range paths {
		f := c.formatSingle(p)
		if f != "" {
			out = append(out, f)
		}
	}
	return strings.Join(out, "\n")
}

// 自然排序（等价于 Windows StrCmpLogicalW：图片1.jpg < 图片2.jpg < 图片10.jpg）
func naturalLess(a, b string) bool {
	ra := []rune(strings.ToLower(a))
	rb := []rune(strings.ToLower(b))
	ia, ib := 0, 0
	for ia < len(ra) && ib < len(rb) {
		if unicode.IsDigit(ra[ia]) && unicode.IsDigit(rb[ib]) {
			sa := ia
			for ia < len(ra) && unicode.IsDigit(ra[ia]) {
				ia++
			}
			sb := ib
			for ib < len(rb) && unicode.IsDigit(rb[ib]) {
				ib++
			}
			na := strings.TrimLeft(string(ra[sa:ia]), "0")
			nb := strings.TrimLeft(string(rb[sb:ib]), "0")
			if len(na) != len(nb) {
				return len(na) < len(nb)
			}
			if na != nb {
				return na < nb
			}
			if (ia - sa) != (ib - sb) {
				return (ia - sa) < (ib - sb)
			}
			continue
		}
		if ra[ia] != rb[ib] {
			return ra[ia] < rb[ib]
		}
		ia++
		ib++
	}
	return len(ra) < len(rb)
}

func copyToClipboard(text string) error {
	if text == "" {
		return nil
	}
	cmd := exec.Command("/usr/bin/pbcopy")
	// 强制注入 UTF-8 Locale，避免从 Finder launchd 启动时中文路径乱码
	env := os.Environ()
	env = append(env, "LANG=en_US.UTF-8", "LC_ALL=en_US.UTF-8", "LC_CTYPE=UTF-8")
	cmd.Env = env
	cmd.Stdin = strings.NewReader(text)
	return cmd.Run()
}

func handleCopy(rawPaths []string) error {
	seen := make(map[string]bool, len(rawPaths))
	cleaned := make([]string, 0, len(rawPaths))
	for _, p := range rawPaths {
		trimmed := strings.TrimSpace(p)
		if trimmed == "" || seen[trimmed] {
			continue
		}
		seen[trimmed] = true
		cleaned = append(cleaned, trimmed)
	}
	if len(cleaned) == 0 {
		return nil
	}
	if len(cleaned) > 1 {
		sort.Slice(cleaned, func(i, j int) bool {
			return naturalLess(cleaned[i], cleaned[j])
		})
	}
	cfg := loadConfig()
	return copyToClipboard(cfg.formatPaths(cleaned))
}

func xmlEscape(s string) string {
	r := strings.NewReplacer(
		"&", "&amp;",
		"<", "&lt;",
		">", "&gt;",
		`"`, "&quot;",
		"'", "&apos;",
	)
	return r.Replace(s)
}

func installFinderWorkflow(exePath string, cfg AppConfig) error {
	title := strings.TrimSpace(cfg.MenuTitle)
	if title == "" {
		title = "复制完整路径"
	}
	wfDir := workflowDirPath(title)
	contentsDir := filepath.Join(wfDir, "Contents")
	if err := os.MkdirAll(contentsDir, 0755); err != nil {
		return err
	}

	infoPlist := fmt.Sprintf(`<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
	<key>NSServices</key>
	<array>
		<dict>
			<key>NSBackgroundColorName</key>
			<string>background</string>
			<key>NSIconName</key>
			<string>NSActionTemplate</string>
			<key>NSMenuItem</key>
			<dict>
				<key>default</key>
				<string>%s</string>
			</dict>
			<key>NSMessage</key>
			<string>runWorkflowAsService</string>
			<key>NSRequiredContext</key>
			<dict>
				<key>NSApplicationIdentifier</key>
				<string>com.apple.finder</string>
			</dict>
			<key>NSSendFileTypes</key>
			<array>
				<string>public.item</string>
			</array>
		</dict>
	</array>
</dict>
</plist>
`, xmlEscape(title))

	shellScript := fmt.Sprintf(`export LANG="en_US.UTF-8"
export LC_ALL="en_US.UTF-8"
export LC_CTYPE="UTF-8"

for BIN in "%s" "$HOME/Applications/一键复制文件地址.app/Contents/MacOS/CopyPathForAI" "/Applications/一键复制文件地址.app/Contents/MacOS/CopyPathForAI" "$HOME/.local/bin/CopyPathForAI"; do
  if [ -x "$BIN" ]; then
    exec "$BIN" --copy "$@"
  fi
done

if [ $# -gt 0 ]; then
  printf "%%s" "$1" > /tmp/.copypathforai_clip
  shift
  for p in "$@"; do
    printf "\n%%s" "$p" >> /tmp/.copypathforai_clip
  done
  /usr/bin/pbcopy < /tmp/.copypathforai_clip
  rm -f /tmp/.copypathforai_clip
fi
`, strings.ReplaceAll(exePath, `"`, `\"`))

	docWflow := fmt.Sprintf(`<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
	<key>AMApplicationBuild</key>
	<string>523</string>
	<key>AMApplicationVersion</key>
	<string>2.10</string>
	<key>AMDocumentVersion</key>
	<string>2</string>
	<key>actions</key>
	<array>
		<dict>
			<key>action</key>
			<dict>
				<key>AMAccepts</key>
				<dict>
					<key>Container</key>
					<string>List</string>
					<key>Optional</key>
					<true/>
					<key>Types</key>
					<array>
						<string>com.apple.cocoa.string</string>
					</array>
				</dict>
				<key>AMActionVersion</key>
				<string>2.0.3</string>
				<key>AMApplication</key>
				<array>
					<string>Automator</string>
				</array>
				<key>AMParameterProperties</key>
				<dict>
					<key>COMMAND_STRING</key>
					<dict/>
					<key>CheckedForUserDefaultShell</key>
					<dict/>
					<key>inputMethod</key>
					<dict/>
					<key>shell</key>
					<dict/>
					<key>source</key>
					<dict/>
				</dict>
				<key>AMProvides</key>
				<dict>
					<key>Container</key>
					<string>List</string>
					<key>Types</key>
					<array>
						<string>com.apple.cocoa.string</string>
					</array>
				</dict>
				<key>ActionBundlePath</key>
				<string>/System/Library/Automator/Run Shell Script.action</string>
				<key>ActionName</key>
				<string>Run Shell Script</string>
				<key>ActionParameters</key>
				<dict>
					<key>COMMAND_STRING</key>
					<string>%s</string>
					<key>CheckedForUserDefaultShell</key>
					<true/>
					<key>inputMethod</key>
					<integer>1</integer>
					<key>shell</key>
					<string>/bin/zsh</string>
					<key>source</key>
					<string></string>
				</dict>
				<key>BundleIdentifier</key>
				<string>com.apple.RunShellScript</string>
				<key>CFBundleVersion</key>
				<string>2.0.3</string>
				<key>CanShowSelectedItemsWhenRun</key>
				<false/>
				<key>CanShowWhenRun</key>
				<true/>
				<key>Category</key>
				<array>
					<string>AMCategoryUtilities</string>
				</array>
				<key>Class Name</key>
				<string>RunShellScriptAction</string>
				<key>InputUUID</key>
				<string>6A9B7E10-2C41-4A1E-9B2A-11E2D3C4B5A6</string>
				<key>Keywords</key>
				<array>
					<string>Shell</string>
					<string>Script</string>
				</array>
				<key>OutputUUID</key>
				<string>8F3C2D11-5B62-4E8F-8A1C-22F3E4D5C6B7</string>
				<key>UUID</key>
				<string>4D1E8A22-9C73-4D2A-B7E1-33A4B5C6D7E8</string>
				<key>UnlocalizedApplications</key>
				<array>
					<string>Automator</string>
				</array>
			</dict>
		</dict>
	</array>
	<key>connectors</key>
	<dict/>
	<key>workflowMetaData</key>
	<dict>
		<key>applicationBundleID</key>
		<string>com.apple.finder</string>
		<key>applicationBundleIDsByPath</key>
		<dict>
			<key>/System/Library/CoreServices/Finder.app</key>
			<string>com.apple.finder</string>
		</dict>
		<key>applicationPath</key>
		<string>/System/Library/CoreServices/Finder.app</string>
		<key>applicationPaths</key>
		<array>
			<string>/System/Library/CoreServices/Finder.app</string>
		</array>
		<key>inputTypeIdentifier</key>
		<string>com.apple.Automator.fileSystemObject</string>
		<key>outputTypeIdentifier</key>
		<string>com.apple.Automator.nothing</string>
		<key>presentationMode</key>
		<integer>15</integer>
		<key>processesInput</key>
		<false/>
		<key>serviceApplicationBundleID</key>
		<string>com.apple.finder</string>
		<key>serviceApplicationPath</key>
		<string>/System/Library/CoreServices/Finder.app</string>
		<key>serviceInputTypeIdentifier</key>
		<string>com.apple.Automator.fileSystemObject</string>
		<key>serviceOutputTypeIdentifier</key>
		<string>com.apple.Automator.nothing</string>
		<key>serviceProcessesInput</key>
		<false/>
		<key>systemImageName</key>
		<string>NSActionTemplate</string>
		<key>useAutomaticInputType</key>
		<false/>
		<key>workflowTypeIdentifier</key>
		<string>com.apple.Automator.servicesMenu</string>
	</dict>
</dict>
</plist>
`, xmlEscape(shellScript))

	if err := os.WriteFile(filepath.Join(contentsDir, "Info.plist"), []byte(infoPlist), 0644); err != nil {
		return err
	}
	if err := os.WriteFile(filepath.Join(contentsDir, "document.wflow"), []byte(docWflow), 0644); err != nil {
		return err
	}

	// 刷新 macOS Services 缓存
	_ = exec.Command("/System/Library/CoreServices/pbs", "-flush").Run()
	_ = exec.Command("/System/Library/CoreServices/pbs", "-update").Run()
	return nil
}

func uninstallFinderWorkflow(cfg AppConfig) error {
	_ = os.RemoveAll(workflowDirPath(cfg.MenuTitle))
	_ = os.RemoveAll(workflowDirPath("复制完整路径"))
	_ = exec.Command("/System/Library/CoreServices/pbs", "-flush").Run()
	_ = exec.Command("/System/Library/CoreServices/pbs", "-update").Run()
	return nil
}

func isWorkflowInstalled(cfg AppConfig) bool {
	st, err := os.Stat(workflowDirPath(cfg.MenuTitle))
	return err == nil && st.IsDir()
}

func runAppleScript(script string) (string, error) {
	cmd := exec.Command("/usr/bin/osascript", "-e", script)
	var out bytes.Buffer
	cmd.Stdout = &out
	err := cmd.Run()
	return strings.TrimSpace(out.String()), err
}

func showAlert(title, msg string) {
	esc := func(s string) string {
		s = strings.ReplaceAll(s, `\`, `\\`)
		return strings.ReplaceAll(s, `"`, `\"`)
	}
	script := fmt.Sprintf(`display dialog "%s" with title "%s" buttons {"好"} default button "好"`, esc(msg), esc(title))
	_, _ = runAppleScript(script)
}

func modeLabel(m FormatMode) string {
	switch m {
	case ModeTilde:
		return "家目录 ~ 简写 (~/Project/main.tex)"
	case ModeBacktick:
		return "Markdown 行内代码 (`/Users/.../main.tex`)"
	case ModeAtPrefix:
		return "带 @ 引用前缀 (@/Users/.../main.tex)"
	case ModeQuoted:
		return "带双引号 (\"/Users/.../main.tex\")"
	default:
		return "纯路径 (/Users/.../main.tex，推荐发给 AI)"
	}
}

func runInteractiveMacGui(exePath string) {
	for {
		cfg := loadConfig()
		status := "○ 未安装"
		if isWorkflowInstalled(cfg) {
			status = "● 已启用 (Finder 右键 → 快速操作 → " + cfg.MenuTitle + ")"
		}
		home, _ := os.UserHomeDir()
		sample := cfg.formatSingle(filepath.Join(home, "Documents", "论文1", "main.tex"))

		prompt := fmt.Sprintf("状态：%s\\n当前格式：%s\\n预览：%s\\n\\n请选择操作：",
			strings.ReplaceAll(status, `"`, `\"`),
			strings.ReplaceAll(modeLabel(cfg.FormatMode), `"`, `\"`),
			strings.ReplaceAll(sample, `"`, `\"`),
		)

		script := fmt.Sprintf(`choose from list {"1. 一键安装 / 更新 Finder 右键菜单", "2. 切换复制路径格式", "3. 测试复制当前程序路径", "4. 卸载 Finder 右键菜单"} with title "一键复制文件地址 (macOS AI 助手版)" with prompt "%s" default items {"1. 一键安装 / 更新 Finder 右键菜单"} OK button name "确定" cancel button name "关闭"`, prompt)
		choice, err := runAppleScript(script)
		if err != nil || choice == "" || choice == "false" {
			return
		}

		if strings.HasPrefix(choice, "1.") {
			_ = cfg.save()
			if err := installFinderWorkflow(exePath, cfg); err != nil {
				showAlert("安装失败", err.Error())
			} else {
				showAlert("安装成功", "已安装到 Finder 右键菜单！\n\n使用方法：在访达（Finder）中右键任意单个或多个文件/文件夹 →「快速操作」→「"+cfg.MenuTitle+"」即可复制完整路径。")
			}
		} else if strings.HasPrefix(choice, "2.") {
			fmtScript := `choose from list {"纯路径（推荐，直接粘贴发给 AI）", "家目录 ~ 简写（~/Documents/...）", "Markdown 行内代码（` + "`/Users/...`" + `）", "带 @ 引用前缀（@/Users/...）", "带双引号（\"/Users/...\"）"} with title "选择复制路径格式" with prompt "选择复制到剪贴板的格式：" default items {"纯路径（推荐，直接粘贴发给 AI）"}`
			fChoice, ferr := runAppleScript(fmtScript)
			if ferr == nil && fChoice != "" && fChoice != "false" {
				switch {
				case strings.HasPrefix(fChoice, "家目录"):
					cfg.FormatMode = ModeTilde
				case strings.HasPrefix(fChoice, "Markdown"):
					cfg.FormatMode = ModeBacktick
				case strings.HasPrefix(fChoice, "带 @"):
					cfg.FormatMode = ModeAtPrefix
				case strings.HasPrefix(fChoice, "带双引号"):
					cfg.FormatMode = ModeQuoted
				default:
					cfg.FormatMode = ModePlain
				}
				_ = cfg.save()
			}
		} else if strings.HasPrefix(choice, "3.") {
			formatted := cfg.formatSingle(exePath)
			if err := copyToClipboard(formatted); err != nil {
				showAlert("复制失败", err.Error())
			} else {
				showAlert("测试成功", "已复制到剪贴板：\n\n"+formatted+"\n\n可直接按 ⌘V 粘贴到 AI 对话框。")
			}
		} else if strings.HasPrefix(choice, "4.") {
			_ = uninstallFinderWorkflow(cfg)
			showAlert("卸载完成", "已从 Finder 右键快速操作中移除。")
		}
	}
}

func hasFlag(args []string, flag string) bool {
	for _, a := range args {
		if strings.EqualFold(a, flag) {
			return true
		}
	}
	return false
}

func main() {
	exePath, err := os.Executable()
	if err == nil {
		if resolved, rerr := filepath.EvalSymlinks(exePath); rerr == nil {
			exePath = resolved
		}
	}

	args := os.Args[1:]
	if len(args) > 0 {
		switch strings.ToLower(args[0]) {
		case "--copy":
			_ = handleCopy(args[1:])
			return
		case "--install":
			cfg := loadConfig()
			_ = cfg.save()
			if err := installFinderWorkflow(exePath, cfg); err != nil {
				fmt.Fprintln(os.Stderr, "安装失败:", err)
				os.Exit(1)
			}
			if !hasFlag(args, "--silent") {
				fmt.Println("✅ Finder 右键快速操作「" + cfg.MenuTitle + "」已安装生效！")
			}
			return
		case "--uninstall":
			cfg := loadConfig()
			_ = uninstallFinderWorkflow(cfg)
			if !hasFlag(args, "--silent") {
				fmt.Println("✅ Finder 右键快速操作已清理卸载。")
			}
			return
		}
	}

	runInteractiveMacGui(exePath)
}

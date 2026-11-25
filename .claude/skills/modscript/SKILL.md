---
name: modscript
description: 撰寫、修改、檢查與執行 ModScript（.mbs）腳本——一種逐行操作 Modbus TCP/RTU 裝置（PLC、變頻器、儀表）的腳本語言，使用 coil[]/di[]/ir[]/hr[] 位址、wait/expect/repeat/loop/finally 等陳述句。當使用者要讀寫 Modbus 暫存器、把測試或操作流程寫成腳本、把暫存器表轉成 script、解讀 MS1xxx/MS2xxx/MS3xxx 診斷、或使用 modscript check/run CLI 時使用，即使沒有明說「ModScript」也適用。
---

# ModScript（入口）

這是給 Claude Code 自動發現用的入口。完整的 skill 放在專案根目錄的 `skills/modscript/`（Agent Skills 格式，可給其他 agent 工具使用）：

1. 先讀 `skills/modscript/SKILL.md`，照裡面的安全規則與工作流程做。
2. 需要細節時讀 `skills/modscript/references/` 底下的 `language.md`、`cookbook.md`、`diagnostics.md`、`cli.md`。

不要在這個檔案寫內容；修改請改 `skills/modscript/`（測試會檢查兩邊的 name 與 description 一致）。

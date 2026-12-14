# ModScript 教學 Wiki

ModScript 是一種專門用來**操作 Modbus 裝置**（PLC、變頻器、儀表）的腳本語言，副檔名 `.mbs`。

你可以把「打開馬達 → 等它轉起來 → 檢查讀值 → 最後一定要關掉」這種操作流程，一行一行寫下來，交給執行器去跑。執行器**逐行執行**，每一行送出的 Modbus 封包都看得到，也可以單步、下斷點、隨時停止。

```mbs
connect tcp "192.168.1.10:502" unit 1 timeout 1s

coil[0] = ON                                    // 啟動
wait di[0] == ON timeout 5s else fail "5 秒內沒有進入運轉"
log "目前轉速 = {ir[10]}"

finally {
    coil[0] = OFF                               // 不論成功或失敗都會關掉
}
```

## 目錄

| 頁面 | 你會學到 |
|---|---|
| [1. 快速開始](01-Getting-Started.md) | 建置工具、寫第一支 script、用模擬裝置試跑 |
| [2. 位址與資料型別](02-Addresses-and-Types.md) | `coil` / `di` / `ir` / `hr`、範圍、bit、32 位元與浮點數、字串 |
| [3. 變數、運算與 log](03-Variables-and-Expressions.md) | `let`、運算子、字串插值 |
| [4. 等待與流程控制](04-Control-Flow.md) | `wait`（含持續成立 `for`）、`delay`、`elapsed`、`expect`、`if`、`repeat`、`while`、`loop`、`break`、`continue` |
| [5. finally 與錯誤處理](05-Errors-and-Finally.md) | 安全復歸、`try` / `catch` / `retry`、斷線重連 |
| [6. 完整範例](06-Examples.md) | 從需求到 script 的實際寫法 |
| [7. 常見錯誤](07-Pitfalls.md) | 新手最常踩的坑與診斷代碼 |
| [8. 多台裝置](08-Multiple-Devices.md) | `connect … as 名稱`、`plc.hr[0]`、共用一條 RTU 匯流排 |
| [9. 副程式](09-Subroutines.md) | `sub`、`return`、把裝置當參數、單步進入 / 跳出 |

## 三個一定要記得的觀念

1. **一行一個陳述句**，沒有 `;`。區塊的 `{` 寫在行尾、`}` 獨立一行。
2. **位址出現就是讀寫**：`hr[0]` 寫在 `=` 左邊是寫入，出現在運算式裡就是讀取，每次都會送封包。
3. **Modbus 寫入會讓真實設備動作**。先用 `--sim`（模擬裝置）試跑，會改變裝置狀態的 script 一定要寫 `finally` 把裝置恢復到安全狀態。

## 更多參考

這份 wiki 是入門教學，只挑重點講。完整的規則請看：

- [語言參考](../../skills/modscript/references/language.md)：每個語法的完整語意
- [常用寫法](../../skills/modscript/references/cookbook.md)：更多可直接套用的範例
- [診斷代碼](../../skills/modscript/references/diagnostics.md)：每個 MSxxxx 的原因與修正
- [CLI](../../skills/modscript/references/cli.md)：`modscript check / run / fmt` 的所有選項
- [examples/](../../examples/)：範例腳本

grammar ModScript;

// 與 SPEC.md 第 5 節相同，差異記錄於 docs/decisions.md（D-001、D-002、D-044、D-049、D-050、D-051、D-052、D-055、D-058）。

// ================= parser =================
script       : NL* (stmt (NL+ stmt)*)? NL* (finallyBlock NL*)? EOF ;
finallyBlock : 'finally' block ;
block        : '{' NL* (stmt NL+)* '}' ;

stmt         : connectStmt | unitStmt | optionStmt
             | writeStmt   | letStmt   | constStmt | assignStmt
             | waitStmt    | delayStmt | expectStmt | failStmt | logStmt
             | ifStmt      | repeatStmt | whileStmt | loopStmt | breakStmt | continueStmt
             | tryStmt     | retryStmt
             | subDecl     | callStmt   | returnStmt
             ;

// as：有名稱的裝置（D-049）
connectStmt  : 'connect' transport=('tcp' | 'rtu') STRING connOpt* ('as' device=ID)? ;
connOpt      : key=('unit' | 'timeout' | ID) (literal | ID) ;   // ID: baud, parity, stopbits；值可為 ID（parity N）
unitStmt     : 'unit' expr ;
optionStmt   : 'option' ID '=' (ID | literal) ;

writeStmt    : regRef '=' expr ;
letStmt      : 'let' ID '=' expr ;
assignStmt   : ID '=' expr ;            // 指定已宣告的變數（D-058）
constStmt    : 'const' ID '=' expr ;   // 全域常數（D-055）。只能在最上層、值必須是常數由 Analyzer 檢查（MS1127）

waitStmt     : 'wait' expr ('for' expr)? ('every' expr)? ('timeout' expr)? ('else' failStmt)? ;   // for：持續成立（D-052）
delayStmt    : 'delay' expr ;
expectStmt   : 'expect' expr ('else' failStmt)? ;
failStmt     : 'fail' STRING? ;
logStmt      : 'log' STRING ;

ifStmt       : 'if' expr block ('else' (ifStmt | block))? ;
repeatStmt   : 'repeat' expr ('as' ID)? block ;
whileStmt    : 'while' expr ('timeout' expr)? block ;
loopStmt     : 'loop' block ;
breakStmt    : 'break' ;
continueStmt : 'continue' ;   // D-050

// try / catch / retry（D-044）。類別名稱是否有效由 Analyzer 檢查（MS1115）
tryStmt      : 'try' block catchClause+ ;
catchClause  : 'catch' (errorKind (',' errorKind)*)? block ;
errorKind    : ID | 'fail' ;
retryStmt    : 'retry' ;

// 副程式（D-051）。sub 只能在最上層、return 的位置、呼叫的位置都由 Analyzer 檢查（MS1121、MS1123、MS1125）
subDecl      : 'sub' name=ID '(' (ID (',' ID)*)? ')' block ;
callStmt     : call ;
returnStmt   : 'return' expr? ;
call         : name=ID '(' (expr (',' expr)*)? ')' ;

regRef       : (device=ID '.')? space=('coil' | 'di' | 'hr' | 'ir')    // 裝置前綴（D-049）
               '[' expr ('..' expr)? ']'
               ('.' INT)?
               (':' dtype)? ;
dtype        : 'u16' | 'i16' | 'u32' | 'i32' | 'f32' | 'f64' | 'ascii' ;   // ascii 見 D-047

expr         : '(' expr ')'                                          # Paren
             | regRef                                                # Read
             | '[' expr (',' expr)* ']'                              # Array
             | literal                                               # Lit
             | call                                                  # CallE
             | 'elapsed'                                             # Elapsed   // D-052
             | ID                                                    # Var
             | op=('-' | '~') expr                                   # Unary
             | expr op=('*' | '/' | '%') expr                        # Mul
             | expr op=('+' | '-') expr                              # Add
             | expr op=('<<' | '>>') expr                            # Shift
             | expr op='&' expr                                      # BitAnd
             | expr op='|' expr                                      # BitOr
             | expr op=('==' | '!=' | '<' | '<=' | '>' | '>=') expr  # Cmp
             | 'not' expr                                            # Not
             | expr 'and' expr                                       # And
             | expr 'or' expr                                        # Or
             ;

// 字串插值 {expr} 的二次解析入口（D-002）
interpolationExpr : expr EOF ;

literal      : INT | HEX | FLOAT | DURATION | STRING
             | 'ON' | 'OFF' | 'true' | 'false' ;

// ================= lexer =================
DURATION     : DIGITS ('ms' | 's' | 'm' | 'h') ;   // 'h' 見 D-003
HEX          : '0x' [0-9a-fA-F]+ ;
FLOAT        : DIGITS '.' DIGITS ;
INT          : DIGITS ;
fragment DIGITS : [0-9]+ ;
STRING       : '"' (~["\\\r\n] | '\\' .)* '"' ;
ID           : [a-zA-Z_] [a-zA-Z_0-9]* ;
COMMENT      : ('//' | '#') ~[\r\n]* -> channel(HIDDEN) ;   // 不進 parser；formatter 需要（D-043）
NL           : '\r'? '\n' ;
WS           : [ \t]+ -> skip ;

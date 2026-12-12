# 110CN 客户端请求路由审计

工具从 110CN Host 的正式服务注册构造请求表，用匹配的只读 PVF 和 profile 加载资源门槛。默认对照攻坚频道开启与关闭两套配置。命令使用临时配置目录、离线写租约和内存公会扩展实例，不启动监听器或数据库。比较范围覆盖频道和游戏 TCP 请求，以及从 TCP 分发层直接接管的组队命令。启动器票据、UDP 游戏数据和业务报文回放不在这张表内。

在仓库根运行。知识库构建器使用已有匹配客户端二进制缓存或配置中登记的重建版客户端和索引资料。

```powershell
python Docs/110CN/protocol-db/build_knowledge_db.py
dotnet build Server/src/Serve100.Host/Serve100.Host.csproj -c Release -m:2
python Tool/Client110RouteAudit/audit.py --host-dll Server/artifacts/bin/Serve100.Host/release/Serve100.Host.dll --pvf <Script.pvf> --profile <Client110Profile.json> --observed <observed.csv> --output <out>
python -m unittest discover -s Tool/Client110RouteAudit -v
```

`--observed` 可省略。CSV 以 `transport,packet_class,opcode` 标识一条请求，可附 `dispatch_count,unsupported_count,zero_reply_count,rejected_count`。历史日志里的未识别次数按当时运行版本记录。输出保留 Host、PVF、profile、知识库、二进制缓存和观察文件哈希。

- `client-requests.csv` 和 `client-requests.jsonl` 是同一份逐项清单，包含当前处理器链、组队第 3 字节分支、攻坚配置差异、协议证据和历史观察。
- `route-summary.json` 汇总当前注册、未挂载和观察范围。知识库的旧静态解析结果另存于 `knowledge_status`。
- `enum_only` 表示仅命令枚举名称有证据。 `no_sample_in_input` 表示本次观察文件中无该请求。
- `observation_only` 表示当前只记录请求。 `telemetry` 表示按遥测格式处理。 `compatibility_reply` 和 `static_reply` 区分兼容性应答与完整业务。 `handler` 仅说明请求已接入处理器。 多路由装饰器的实际处理分支仍受包体、场景与资格控制。
- `party_modes` 的 `short` 表示短于 3 字节。数字表示正文第 3 字节的匹配值，`all` 表示分发层不按该字节区分。匹配分发入口后仍会做实际包长和资格校验。

审计结果用于复查请求是否漏接。原生枚举、零回包次数与已挂载处理器各自不足以证明功能在客户端已经完成。

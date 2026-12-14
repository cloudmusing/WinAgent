# -*- coding: utf-8 -*-
"""一次性迁移:conversations.db 历史数据换用工具正名(2026-10-09 命名对齐批)。

背景:工具名对齐第一批(beaf709)起,请求清单/新会话使用正名(read/write/edit/grep/glob),
第二批(03ec687)参数名对齐(pattern/path),显示层修复(c9dd9cd)只对新会话生效。
本脚本把**已落库的历史**全部迁移到正名——旧会话重载/续聊显示一致,且 assistant 历史
tool_use 名与请求 tools 清单同域(消除 Anthropic tool_use 名校验失配风险)。

处理面(仅五件套;fs_list_dir 无正名不动):
  messages.name                —— role='tool' 的工具名,整值替换
  messages.content/llm_content —— role='assistant' 的 tool_use 块,精准模式 "name":"fs_x"
  trajectory_events.title      —— 词边界替换(裸工具名/approval 短语)
  trajectory_events.preview    —— 参数键名 query→pattern / rootPath→path + "name":"fs_x" 模式
                                  (值不动:搜索 fs_grep 字样的调用参数保持原样)

用法:先关闭宿主(WinAgent.exe),脚本自带备份 conversations.db.bak-toolnames。
"""
import io
import os
import re
import shutil
import sqlite3
import sys

NAMES = {
    "fs_read_file": "read",
    "fs_write_file": "write",
    "fs_edit_file": "edit",
    "fs_grep": "grep",
    "fs_glob": "glob",
    "fs_list_dir": "ls",   # 2026-10-09 补:消除清单最后一个 fs_ 前缀(9fb94c0)
    "fs_mkdir": "mkdir",   # 同日补:fs_mkdir/fs_delete 漏网之鱼
    "fs_delete": "delete",
}
PARAMS = {"query": "pattern", "rootPath": "path"}


def migrate(db_path):
    bak = db_path + ".bak-toolnames"
    if not os.path.exists(bak):
        shutil.copy2(db_path, bak)
        print("backup:", bak)
    else:
        print("backup already exists, keep existing:", bak)

    con = sqlite3.connect(db_path)
    cur = con.cursor()
    stats = {"name": 0, "assistant_blocks": 0, "input_keys": 0, "traj_title": 0, "traj_preview": 0}

    # 1) messages.name(role='tool')
    for old, new in NAMES.items():
        n = cur.execute("UPDATE messages SET name=? WHERE role='tool' AND name=?", (new, old)).rowcount
        stats["name"] += n

    # 2) assistant content/llm_content 的 tool_use 块(精准 JSON 模式,不动 text/thinking 块里的同名文本)
    pattern_name = {old: '"name":"%s"' % old for old in NAMES}
    # 全量扫 assistant 行(不做 LIKE 预筛——input 值内键为转义形态 \"query\":,LIKE 模式易踩转义坑)
    rows = cur.execute("SELECT id, content, llm_content FROM messages WHERE role='assistant'").fetchall()
    for (mid, content, llm) in rows:
        c2 = content or ""
        l2 = llm or ""
        for old, new in NAMES.items():
            pat = pattern_name[old]
            rep = '"name":"%s"' % new
            if pat in c2:
                stats["assistant_blocks"] += c2.count(pat)
                c2 = c2.replace(pat, rep)
            if pat in l2:
                l2 = l2.replace(pat, rep)
        # 2b) 旧参数键迁移:仅 grep/glob 块的 input 内(query→pattern/rootPath→path)。
        #     不可全局替换——web_search 的 query 是活跃参数。input 体内键为 SafeJson 的
        #     \u0022 unicode 转义形态(\" 形态一并兜底)。
        def fix_input(m):
            body = m.group(2)
            fixed = body
            for a, b in ((r'\u0022query\u0022:', r'\u0022pattern\u0022:'),
                         (r'\u0022rootPath\u0022:', r'\u0022path\u0022:'),
                         ('\\"query\\":', '\\"pattern\\":'),
                         ('\\"rootPath\\":', '\\"path\\":')):
                fixed = fixed.replace(a, b)
            if fixed != body:
                stats["input_keys"] += 1
            return m.group(1) + fixed + m.group(3)
        input_re = re.compile(r'("name":"(?:grep|glob)","input":")((?:[^"\\]|\\.)*)(")')
        c2 = input_re.sub(fix_input, c2)
        l2 = input_re.sub(fix_input, l2)
        if c2 != content or l2 != llm:
            cur.execute("UPDATE messages SET content=?, llm_content=? WHERE id=?", (c2, l2, mid))

    # 3) trajectory_events.title(词边界——裸工具名与 "已允许 — fs_grep" 类短语)
    word_re = re.compile(r"\b(%s)\b" % "|".join(re.escape(o) for o in NAMES))
    rows = cur.execute("SELECT id, title, preview FROM trajectory_events WHERE title LIKE '%fs_%' OR preview LIKE '%fs_%'").fetchall()
    for (tid, title, preview) in rows:
        t2 = word_re.sub(lambda m: NAMES[m.group(1)], title or "")
        p2 = preview or ""
        for old, new in NAMES.items():
            p2 = p2.replace('"name":"%s"' % old, '"name":"%s"' % new)
        for old_p, new_p in PARAMS.items():
            p2 = p2.replace('"%s":' % old_p, '"%s":' % new_p)
        if t2 != title:
            stats["traj_title"] += 1
        if p2 != preview:
            stats["traj_preview"] += 1
        if t2 != title or p2 != preview:
            cur.execute("UPDATE trajectory_events SET title=?, preview=? WHERE id=?", (t2, p2, tid))

    con.commit()
    # 校验:五件套残留计数
    leftover_name = sum(cur.execute("SELECT COUNT(*) FROM messages WHERE role='tool' AND name=?", (o,)).fetchone()[0] for o in NAMES)
    leftover_blocks = cur.execute("SELECT COUNT(*) FROM messages WHERE role='assistant' AND (content LIKE '%\"name\":\"fs_grep\"%' OR content LIKE '%\"name\":\"fs_read_file\"%')").fetchone()[0]
    con.close()
    print("migrated:", stats)
    print("leftover tool-name rows:", leftover_name, "| leftover tool_use blocks:", leftover_blocks)
    if leftover_name or leftover_blocks:
        print("WARNING: leftovers remain — inspect manually")
        return 1
    return 0


if __name__ == "__main__":
    db = sys.argv[1] if len(sys.argv) > 1 else os.path.join(os.environ["APPDATA"], "WinAgent", "conversations.db")
    sys.exit(migrate(db))

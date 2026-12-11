"""Run against a local CloudConversation process (loopback and test data only)."""
import json, os
from urllib.request import urlopen, Request

BASE=os.getenv('FIXTURE_URL','http://127.0.0.1:4189')
def get(path, payload=None):
    kwargs = {} if payload is None else {'data':json.dumps(payload).encode(),'headers':{'Content-Type':'application/json'}}
    with urlopen(Request(BASE+path,**kwargs), timeout=8) as response:
        return json.load(response)
original="原有草稿：\n"
reply="您好，已收到。\n请告诉我预计参加人数，我来帮您确认方案。"
cases=[
    ('未绑定阻止填入',{'bound':False},'解绑'),
    ('未选定输入框阻止填入',{'focused':False},'没有恢复焦点'),
    ('窗口最小化时阻止填入',{'minimized':True},'最小化'),
    ('中途切走焦点阻止填入',{'switchFocus':True},'输入焦点发生变化'),
    ('剪贴板变化阻止填入',{'changeClipboard':True},'剪贴板内容发生变化'),
    ('保留原草稿、仅追加一次、不发送',{},None),
]
for label, patch, reason in cases:
    payload={'bound':True,'focused':True,'minimized':False,'draft':original,'switchFocus':False,'changeClipboard':False}|patch
    r=get('/fill',payload)
    assert r['sendCount']==0, r
    if reason:
        assert reason in r['message'] and r['draft']==original and not r['verified'] and r['pasteCount']==0, r
    else:
        assert r['draft']==original+reply and r['verified'] and r['pasteCount']==1, r
    print('PASS',label)
right=get('/dock?left=140&side=right'); left=get('/dock?left=740&side=right')
assert right['target']['right']==right['dock']['left'],right
print('PASS 默认贴靠右侧')
assert left['target']['left']==left['dock']['right'],left
print('PASS 靠近屏幕右缘时自动改贴左侧')
print('8 项通过；0 条实际消息')

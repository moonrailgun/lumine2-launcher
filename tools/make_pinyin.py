from pathlib import Path
import sys
from zipfile import ZipFile
import gzip,collections,unicodedata
z=ZipFile(sys.argv[1])
def fields(name,kind):
 for line in z.read(name).decode().splitlines():
  if '\t'+kind+'\t' not in line:continue
  code,k,val=line.split('\t',2)
  yield chr(int(code[2:],16)),val
levels=dict(fields('Unihan_DictionaryLikeData.txt','kGradeLevel'))
han=collections.defaultdict(list); spell={}
for ch,vals in fields('Unihan_Readings.txt','kMandarin'):
 if not 0x4e00<=ord(ch)<=0x9fff:continue
 try: gb=ch.encode('gb2312')
 except UnicodeEncodeError:continue
 for value in vals.split():
  raw=unicodedata.normalize('NFD',value.lower())
  py=''.join(c for c in raw.replace('u\u0308','v') if not unicodedata.combining(c))
  if not py.isascii():continue
  spell.setdefault(ch,py)
  han[py].append(((0 if gb[0]<0xd8 else 1,int(levels.get(ch,9)),gb),ch))
phrases='前进 后退 向左 向右 向前 向后 停止 暂停 继续 取消 等待 返回 走过去 角色 目标 切换 移动 跟随 敌人 任务 主线 支线 地图 打开 背包 关闭 走到 前面 后面 左边 右边 画面 对话 观察 原地 跳跃 冲刺 战斗 使用 技能 攻击 防御 转身 进入 离开 看看 游戏 现在 暂时 窗口 菜单 不要 先别 停下来 接下来 看向 寻找 出口 入口 标记 传送 方向 镜头 视角 距离 位置 按钮 点击 门口 拾取 走路 跑步 靠近 跟着 自动 再次 开始 停在 路口 转向 右转 左转 调整 当前 优先 只观察 向前走 原地等待 打开地图 停止攻击 继续探索 返回主线 停在原地'.split()
rows=[]
for phrase in phrases:
 if all(c in spell for c in phrase):rows.append(('p',''.join(spell[c] for c in phrase),phrase))
rows.extend([('p','chongxin','重新'),('p','chonglai','重来')])
rows.extend(('s',key,''.join(ch for _,ch in sorted(values))) for key,values in sorted(han.items()))
data='\n'.join(kind+' '+key+' '+val for kind,key,val in rows).encode()
Path('assets/pinyin.gz').write_bytes(gzip.compress(data,compresslevel=9,mtime=0))
print('Pinyin syllables',len(han),'characters',len(spell),'compressed bytes',Path('assets/pinyin.gz').stat().st_size)

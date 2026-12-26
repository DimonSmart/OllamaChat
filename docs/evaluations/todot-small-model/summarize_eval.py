#!/usr/bin/env python3
"""Summarize real synthetic-to-dot native test traces and SSE captures."""
import json, sys, pathlib, re


def summarize(run):
    p=pathlib.Path(run + '.jsonl')
    rows=[json.loads(line) for line in p.read_text().splitlines()]
    data={'run':run,'checks':[], 'turns':[], 'deliveries':[], 'transport':[]}
    for row in rows:
        d=row['data']; kind=row['kind']; sec=round(row['timeSeconds'],3)
        if kind=='start': data['start']=d
        elif kind=='check': data['checks'].append({'name':d['name'],'pass':d['pass']})
        elif kind=='prompt': data['turns'].append({'prompt':d['prompt'],'expected':d['expected'],'sentAt':sec})
        elif kind=='accepted':
            data['turns'][-1].update({'acceptedAt':sec,'sendResult':d['sendResult'],'tasks':d['tasks']})
        elif kind=='direct': data['turns'][-1]['direct']=d['answer']
        elif kind=='delivered':
            data['deliveries'].append({'at':sec, 'task':d['task'],'rootAnswer':d['rootAnswer'],
              'childMessages':d['childMessages'],'childTools':[{'name':t['OriginalName'],'arguments':t['Arguments'],'result':t['Result'],'error':t['Error']} for t in (d['childTools'] or [])]})
        elif kind in ('restored','final','exception'): data[kind]={'at':sec, **d}
    tdir=pathlib.Path(run+'-transport'); reqs=tdir/'requests.jsonl'
    if reqs.exists():
        for l in reqs.read_text().splitlines():
            req=json.loads(l); p=tdir / f"response-{req['id']:03d}.raw"
            if not p.exists(): continue
            content=[]; calls={}; finish=''; usage={}
            for line in p.read_text(errors='replace').splitlines():
                if not line.startswith('data: ') or '[DONE]' in line: continue
                o=json.loads(line[6:]); usage=o.get('usage') or usage
                if not o.get('choices'): continue
                a=o['choices'][0]; delta=a.get('delta',{}); content.append(delta.get('content') or ''); finish=a.get('finish_reason') or finish
                for call in delta.get('tool_calls') or []:
                    c=calls.setdefault(call['index'],{'name':'','arguments':''}); fn=call.get('function',{})
                    c['name']+=fn.get('name',''); c['arguments']+=fn.get('arguments','')
            data['transport'].append({'request':req,'finish':finish,'toolCalls':list(calls.values()),'text':''.join(content),'usage':usage})
    log=pathlib.Path(run+'-llama.log')
    if log.exists():
        data['timings']=[line.split('slot print_timing: ',1)[-1] for line in log.read_text().splitlines() if 'slot print_timing:' in line and ('prompt eval time =' in line or 'eval time =' in line)]
    return data

if __name__=='__main__':
    print(json.dumps([summarize(r) for r in sys.argv[1:]],ensure_ascii=False,indent=2))

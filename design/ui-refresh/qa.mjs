
import fs from 'node:fs/promises';
import path from 'node:path';
import {spawn} from 'node:child_process';
import {pathToFileURL} from 'node:url';
const root=path.resolve('design/ui-refresh');
const output=path.join(root,'screenshots');
await fs.mkdir(output,{recursive:true});
const profile=path.resolve('test-output/ui-prototype-browser-'+Date.now());
await fs.mkdir(profile,{recursive:true});
const browser=spawn('C:\\Program Files (x86)\\Microsoft\\Edge\\Application\\msedge.exe',['--headless=new','--disable-gpu','--no-first-run','--no-default-browser-check','--disable-extensions','--user-data-dir='+profile,'--remote-debugging-port=0','about:blank'],{stdio:'ignore',windowsHide:true});
let ws,seq=0,errors=[],pending=new Map(),report=[];
const pause=ms=>new Promise(r=>setTimeout(r,ms));
try{
 let port;
 for(let n=0;n<100;n++){try{port=(await fs.readFile(path.join(profile,'DevToolsActivePort'),'utf8')).split(/\r?\n/)[0];break;}catch{}await pause(100);}
 if(!port)throw new Error('Headless renderer did not start');
 let targets=await(await fetch('http://127.0.0.1:'+port+'/json')).json();
 let target=targets.find(t=>t.type==='page');
 if(!target)throw new Error('No test page');
 ws=new WebSocket(target.webSocketDebuggerUrl);
 await new Promise((resolve,reject)=>{ws.onopen=resolve;ws.onerror=reject;});
 ws.onmessage=ev=>{let msg=JSON.parse(ev.data);if(msg.id&&pending.has(msg.id)){const p=pending.get(msg.id);pending.delete(msg.id);clearTimeout(p.timer);msg.error?p.reject(Error(JSON.stringify(msg.error))):p.resolve(msg.result);}if(msg.method==='Runtime.exceptionThrown')errors.push(msg.params.exceptionDetails);};
 const call=(method,params={})=>new Promise((resolve,reject)=>{let id=++seq;let timer=setTimeout(()=>{pending.delete(id);reject(Error('CDP timeout '+method));},15000);pending.set(id,{resolve,reject,timer});ws.send(JSON.stringify({id,method,params}));});
 const evaluate=async expression=>{const res=await call('Runtime.evaluate',{expression,returnByValue:true,awaitPromise:true});if(res.exceptionDetails)throw Error(res.exceptionDetails.text+' '+(res.exceptionDetails.exception?.description||''));return res.result.value;};
 const size=async(w,h=1100,dpr=1)=>{await call('Emulation.setDeviceMetricsOverride',{width:w,height:h,deviceScaleFactor:dpr,mobile:false});await pause(200);};
 const navigate=async scheme=>{await call('Page.navigate',{url:pathToFileURL(path.join(root,scheme+'.html')).href});for(let n=0;n<40;n++){if(await evaluate('document.readyState==="complete" && !!window.NR_PREVIEW'))break;await pause(100);}await evaluate('document.fonts.ready.then(()=>true)');await pause(240);};
 const shot=async name=>{const m=await call('Page.getLayoutMetrics');const height=Math.min(2300,Math.ceil(m.cssContentSize.height));const s=await call('Page.captureScreenshot',{format:'png',captureBeyondViewport:true,clip:{x:0,y:0,width:Math.ceil(m.cssContentSize.width),height,scale:1}});await fs.writeFile(path.join(output,name+'.png'),Buffer.from(s.data,'base64'));};
 const audit=()=>evaluate('(function(){var bad=[];document.querySelectorAll(".peer-name,.metric-value,.btn,.nav-btn,.page-head h1,.status-pill,.field-title,.auto-hours").forEach(function(el){if(!el.getClientRects().length)return;var r=el.getBoundingClientRect();if(el.scrollWidth>el.clientWidth+3)bad.push({type:"text-overflow",text:el.textContent.trim(),w:el.clientWidth,scroll:el.scrollWidth});if(r.right>innerWidth+1||r.left< -1)bad.push({type:"viewport",text:el.textContent.trim(),left:r.left,right:r.right});});return {page:window.NR_PREVIEW.getState().page,width:innerWidth,documentWidth:document.documentElement.scrollWidth,issues:bad};})()');
 await call('Page.enable');await call('Runtime.enable');
 for(const scheme of ['a','b','c']){
   await size(1440);await navigate(scheme);
   await shot(scheme+'-main');report.push({scheme,...await audit()});
   await evaluate('window.NR_PREVIEW.review()');await pause(200);await shot(scheme+'-review');
   const review=await evaluate('({players:document.querySelectorAll(".review-person").length,manualHidden:Array.from(document.querySelectorAll(".manual-hours")).every(e=>e.classList.contains("hide")),automatic:document.querySelector(".auto-hours").textContent.includes("Steam 自动读取")})');
   if(review.players!==2||!review.manualHidden||!review.automatic)throw Error('Review model failed '+scheme);
   await evaluate('document.querySelector("[data-action=close-dialog]").click(); window.NR_PREVIEW.navigate("history"); var q=document.getElementById("history-search"); q.value="Rook";q.dispatchEvent(new Event("input"));');
   if(await evaluate('document.querySelectorAll("#history-rows tr").length')!==2)throw Error('History search failed '+scheme);
   await evaluate('window.NR_PREVIEW.navigate("blacklist");document.querySelector("[data-action=add-exclusion]").click();document.getElementById("new-exclusion-id").value="76561197960275788";document.getElementById("new-exclusion-name").value="测试朋友";document.getElementById("new-exclusion-note").value="示例备注";document.querySelector("[data-action=save-exclusion]").click();');
   if(await evaluate('window.NR_PREVIEW.getState().exclusions')!==3)throw Error('Exclusion add failed');
   await evaluate('document.querySelector("[data-action=remove-exclusion][data-id=\\"76561197960275788\\"]").click();window.NR_PREVIEW.navigate("sync");document.querySelector("[data-action=column-map]").click();');
   if(await evaluate('document.querySelectorAll(".dialog input").length')!==4)throw Error('Column map failed');
   await evaluate('document.querySelector("[data-action=close-dialog]").click();window.NR_PREVIEW.navigate("overlay");var slider=document.getElementById("opacity");slider.value=75;slider.dispatchEvent(new Event("input"));');
   if(await evaluate('document.getElementById("app").style.getPropertyValue("--overlay-alpha")')!=='0.25')throw Error('Opacity failed');
   await shot(scheme+'-overlay');
   await evaluate('window.NR_PREVIEW.navigate("settings")');report.push({scheme,...await audit()});
   await evaluate('window.NR_PREVIEW.navigate("live");document.getElementById("hours-state").value="private";document.getElementById("hours-state").dispatchEvent(new Event("change"));');
   if(!(await evaluate('document.querySelector("[data-hours-source]").textContent')).includes('未公开'))throw Error('Private hours state failed');
   await evaluate('document.getElementById("connection-state").value="empty";document.getElementById("connection-state").dispatchEvent(new Event("change"));');
   if(!(await evaluate('document.querySelector(".empty h2").textContent')).includes('等待'))throw Error('Empty state failed');
   await navigate(scheme);
   for(const w of [1024,768,480]){
     await size(w);await evaluate('window.NR_PREVIEW.navigate("live")');await pause(200);report.push({scheme,...await audit()});if(w===768)await shot(scheme+'-768');
   }
   await size(1280,1000,2);await evaluate('window.NR_PREVIEW.navigate("live")');report.push({scheme,dpi:200,...await audit()});
 }
 await fs.writeFile(path.join(output,'qa-report.json'),JSON.stringify({errors,checks:report},null,2));
 console.log(JSON.stringify({runtimeErrors:errors.length,checks:report.length,layoutIssues:report.flatMap(r=>r.issues).length,details:report.filter(r=>r.issues.length||r.documentWidth>r.width),screenshots:output},null,2));
 await call('Browser.close').catch(()=>{});ws.close();
}finally{
 if(ws&&ws.readyState===1)ws.close();
 if(browser.exitCode===null)browser.kill();
}

'use strict';
const $=id=>document.getElementById(id);
const post=action=>window.chrome.webview.postMessage({action});
let newsShown='';

document.querySelectorAll('.nav').forEach(button=>button.onclick=()=>{
  document.querySelectorAll('.nav').forEach(other=>other.classList.toggle('active',other===button));
  document.querySelectorAll('.view').forEach(view=>view.hidden=view.id!==button.dataset.view);
});
$('play').onclick=()=>{ $('play').disabled=true; post('play'); };
$('update-launcher').onclick=()=>post('updateLauncher');
$('open-old-minecraft').onclick=()=>post('openOldMinecraft');
$('open-game-folder').onclick=()=>post('openGameFolder');
$('copy-log').onclick=()=>post('copyLog');

function add(parent,tag,text){ const e=document.createElement(tag); e.textContent=text; parent.append(e); return e; }

function render(s){
  $('version').textContent='CodaLauncher '+s.launcherVersion;
  $('installed').textContent=s.installed?'Version '+s.installed:'Not installed yet';
  $('launcher-update').hidden=!s.launcherUpdate;
  $('launcher-update-version').textContent=s.launcherUpdate||'';
  $('update-launcher').disabled=s.working||s.running||s.launcherUpdating;
  $('play').disabled=s.working||s.running||s.launcherUpdating;
  $('play').textContent=s.running?'PLAYING':s.working?(s.percent==null?'WAIT':'UPDATING'):s.installed?'PLAY':'TRY AGAIN';
  $('message').textContent=s.message;
  $('message').classList.toggle('trouble',s.trouble&&!s.running);
  $('bar').hidden=!s.working||s.percent==null;
  $('bar-fill').style.width=(s.percent||0)+'%';
  $('old-minecraft').hidden=!s.oldMinecraft;
  const news=s.news||[], key=JSON.stringify(news);
  $('news-title').hidden=!news.length;
  if(key===newsShown) return;                       // keep the place where somebody is reading
  newsShown=key;
  $('news').replaceChildren(...news.map(n=>{
    const article=document.createElement('article');
    add(article,'time',n.date); add(article,'h3',n.title);
    const list=document.createElement('ul');
    n.text.split('\n').filter(Boolean).forEach(line=>add(list,'li',line.replace(/^- /,'')));
    article.append(list);
    return article;
  }));
}
window.chrome.webview.addEventListener('message',e=>{
  if(e.data.type==='state') render(e.data);
  if(e.data.type==='log'){ add($('log-lines'),'div',e.data.line); $('log-lines').scrollTop=$('log-lines').scrollHeight; }
  if(e.data.type==='logCopied') $('log-copied').textContent='Copied.';
});
post('ready');

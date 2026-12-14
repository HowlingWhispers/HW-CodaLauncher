'use strict';
const $=id=>document.getElementById(id);
const post=(action,more)=>window.chrome.webview.postMessage({action,...more});
let newsShown='', mainAction='play', engineAction='openEngine', signedIn=false;

document.querySelectorAll('.nav').forEach(button=>button.onclick=()=>{
  document.querySelectorAll('.nav').forEach(other=>other.classList.toggle('active',other===button));
  document.querySelectorAll('.view').forEach(view=>view.hidden=view.id!==button.dataset.view);
});
$('play').onclick=()=>{ $('play').disabled=true; post(mainAction); };
$('join').onclick=()=>{ $('join').disabled=true; post('joinServer'); };
$('discord').onclick=()=>{ post(signedIn?'signOut':mainAction); if(!signedIn) document.querySelector('[data-view=game]').click(); };
$('open-discord').onclick=()=>post('openDiscord');
$('engine-discord').onclick=()=>post('openDiscord');
$('open-engine').onclick=()=>{ $('open-engine').disabled=true; post(engineAction); };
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
  signedIn=s.signedIn;
  mainAction=s.signingIn?'cancelSignIn':s.installed&&!s.signedIn?'signIn':'play';
  $('play').textContent=s.running?'PLAYING':s.signingIn?'CANCEL':s.working?(s.percent==null?'WAIT':'UPDATING'):!s.installed?'TRY AGAIN':s.signedIn?'PLAY':'SIGN IN WITH DISCORD';
  $('play').classList.toggle('long',mainAction==='signIn'&&!s.working);
  $('brumm').hidden=!(s.signingIn||s.needsRank||s.message.startsWith('Brumm')||(s.installed&&!s.signedIn));
  $('needs-rank').hidden=!s.needsRank;
  $('needs-rank-text').textContent=s.needsJoin?'Only testers can play right now. Join our Discord first, then ask for the Tester rank there.':'Only testers can play right now. Ask for the Tester rank on our Discord.';
  $('open-discord').textContent=s.needsJoin?'Join our Discord':'Open our Discord';
  $('discord-who').textContent=s.signedIn?'Signed in'+(s.name?' as '+s.name:'')+'.':'You are not signed in.';
  $('discord').textContent=s.signedIn?'Sign out':'Sign in';
  $('discord').disabled=s.working||s.running||s.signingIn||!s.installed;
  const ready=s.installed&&s.signedIn&&!s.signingIn&&s.startsDirect, busy=s.working||s.running||s.launcherUpdating;
  $('join').hidden=!ready;
  $('worlds').hidden=!s.startsDirect;
  $('join').disabled=busy;
  showPlanets(s.planets||[],ready,busy);
  $('message').textContent=s.message;
  $('message').classList.toggle('trouble',s.trouble&&!s.running);
  $('bar').hidden=!s.working||s.percent==null;
  $('bar-fill').style.width=(s.percent||0)+'%';
  $('old-minecraft').hidden=!s.oldMinecraft;
  $('engine-installed').textContent=s.engineInstalled?'Version '+s.engineInstalled:'For creators';
  engineAction=s.signingIn?'cancelSignIn':!s.signedIn?'signIn':'openEngine';
  $('open-engine').disabled=s.working||s.engineRunning||s.launcherUpdating;
  $('open-engine').textContent=s.engineRunning?'OPEN NOW':s.signingIn?'CANCEL':s.working?'WAIT':s.signedIn?'OPEN':'SIGN IN WITH DISCORD';
  $('open-engine').classList.toggle('long',engineAction==='signIn'&&!s.working);
  $('engine-message').textContent=!s.signedIn&&!s.signingIn?'Sign in with Discord. Brumm lets in who has the Creator rank.':s.engineMessage||(s.creator?'You are a creator. Have fun!':'For who has the Creator rank on our Discord.');
  $('engine-message').classList.toggle('trouble',!!s.engineTrouble&&!s.engineRunning);
  $('engine-needs-rank').hidden=!s.engineNeedsRank;
  $('engine-bar').hidden=!s.working||s.percent==null||!s.engineMessage.startsWith('Getting');
  $('engine-bar-fill').style.width=(s.percent||0)+'%';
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
let planetsShown='';
function showPlanets(planets,ready,busy){
  if(!planets.length) $('worlds').hidden=true;
  const key=JSON.stringify([planets,ready,busy]);
  if(key===planetsShown) return;
  planetsShown=key;
  $('worlds-hint').textContent=ready?'Start one straight from here, no menus.':'Sign in with Discord first, then you can start them from here.';
  $('planets').replaceChildren(...planets.map(p=>{
    const card=document.createElement('article');
    add(card,'h3',p.title);
    add(card,'p',p.detail||'a normal planet').className='detail';
    add(card,'time','Last played '+p.played);
    const go=add(card,'button','Play');
    go.disabled=!ready||busy;
    go.onclick=()=>{ go.disabled=true; post('playPlanet',{file:p.file}); };
    return card;
  }));
}
window.chrome.webview.addEventListener('message',e=>{
  if(e.data.type==='state') render(e.data);
  if(e.data.type==='log'){ add($('log-lines'),'div',e.data.line); $('log-lines').scrollTop=$('log-lines').scrollHeight; }
  if(e.data.type==='logCopied') $('log-copied').textContent='Copied.';
});
post('ready');

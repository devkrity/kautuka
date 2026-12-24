import React from 'react';
import {createRoot} from 'react-dom/client';
import {MarkdownRenderer} from '../../src/components/MarkdownRenderer';
import {createKautukaNaradTransport} from '../../src/features/chat/kautuka/createKautukaNaradTransport';
import {createNaradReducer,NARAD_PROFILE_IDS} from '@devkrity/narad';
const root=createRoot(document.getElementById('root'));
const transport=createKautukaNaradTransport({agentId:'agent-1',fetch:window.fetch.bind(window)});
const reducer=createNaradReducer({sessionId:'session-1',activeProfiles:Object.values(NARAD_PROFILE_IDS)});
let last=0;
const log=(kind,i)=>console.log(kind,i,Date.now());
new MutationObserver(()=>{requestAnimationFrame(()=>{let text=document.getElementById('root').innerText;if(text.startsWith('Orbit') && text.length>last){last=text.length;log('draw',last)}})}).observe(document.body,{childList:true,subtree:true,characterData:true});
(async()=>{
for await(const e of transport.subscribeLive('session-1',0)){
 if(!e.sessionSequence)continue;
 log('recv',e.sessionSequence);
 const r=reducer.apply(e);
 if(r.error||r.gap||r.resyncRequired) throw Error('gap');
 const message=reducer.getSnapshot().conversation.messages.find(m=>m.messageId==='reply-2');
 if(message)root.render(<MarkdownRenderer content={message.content}/>);
 if(e.type==='run.finished' && e.runId==='compare'){log('done',message.content.length);break}
}
})();

// Offline mobile artwork study. Use a 240px-wide luminance rendition and
// normalized face boxes. The detector and the image files stay outside this module.
function silhouette(p,w,h){
  // Isolated vertical objects often span a low-detail background. Score
  // contrast against both flanks so a horizon or a single edge cannot win.
  const score = new Float64Array(w);
  for(let x=16;x<w-16;x++)for(let y=14;y<h-15;y++){
    let j=y*w+x;
    for(let r of [7,15]){
      let v=0;
      for(let k of [-6,0,6]){
        let i=j+k*w;
        let a=p[i-r]-p[i],b=p[i+r]-p[i];
        if(a*b>0)v+=Math.sign(a)*Math.min(Math.abs(a),Math.abs(b));
      }
      score[x]+=Math.max(0,Math.abs(v)-120)**2;
    }
  }
  const smooth=score.map((v,i)=>score.slice(Math.max(i-7,0),i+8).reduce((s,t)=>s+t,0))
  const peak=Math.max(...smooth);
  const x=smooth.indexOf(peak);
  let above=0;
  for(let y=6;y<h/2;y++){
    const j=y*w+x;
    if(Math.abs(p[j]-p[j-15])>40 && Math.abs(p[j]-p[j+15])>40) above++;
  }
  return {x:x/w,strength:above>=4 ? peak/(score.reduce((s,t)=>s+t,0)||1) : 0};
}
// Extract word regions at two scales. Detector output is a probability map,
// not recognized strings. Expand shrunken word cores before excluding crops.
function textRegions(bytes,w,h) {
  const labels=Uint8Array.from(bytes,v=>v>65);
  let regions=[];
  for(let i=0;i<labels.length;i++){
    if(!labels[i])continue;
    let queue=[i],sum=0,left=w,right=0,top=h,bottom=0;
    labels[i]=0;
    for(let p=0;p<queue.length;p++){
      const j=queue[p],x=j%w,y=Math.floor(j/w);
      sum+=bytes[j];
      left=Math.min(left,x);right=Math.max(right,x);
      top=Math.min(top,y);bottom=Math.max(bottom,y);
      for(let k of [j-w,j+w,x?j-1:-1,x<w-1?j+1:-1]){
        if(labels[k]){labels[k]=0;queue.push(k)}
      }
    }
    const width=right-left+1,height=bottom-top+1;
    if(sum/queue.length<130 || width<w*.04 || height<h*.023)continue;
    regions.push({x:left/w,w:width/w,y:top/h,h:height/h,pad:Math.max(.03,Math.min(.085,.85*height/w))});
  }
  return regions;
}
// Input rectangles use normalized source coordinates. The same horizontal
// window is used by the preview and the scorecard. No title or QA labels enter here.
function sceneProfile(pixels, w, h) {
  const energy = new Float64Array(w);
  let dark = 0, total = 0;
  for (let y = 2; y < h - 2; y++) {
    for (let x = 2; x < w - 2; x++) {
      const j = y*w+x;
      if (pixels[j] < 12) dark++;
      // Emphasize the upper part of the frame, leaving room for controls.
      const contrast = Math.abs(pixels[j-2]-pixels[j+2])
        + Math.abs(pixels[j-2*w]-pixels[j+2*w]);
      const e = Math.min(90, contrast) ** 1.25 * (y > h*.8 ? .55 : 1);
      energy[x] += e;
      total += e;
    }
  }
  return { subject:silhouette(pixels,w,h),energy: energy.map(e => e / (total || 1)), dark: dark / ((w-4)*(h-4)) };
}

function planCrop({ faces, regions, energy, dark, subject }) {
  const blocked = regions.map(({x,w,pad = .04}) => [x-pad,x+w+pad]);
  const largest = Math.max(0, ...faces.map(f=>f.w));
  const nearCenter = faces.some(f=>Math.abs(f.x+f.w/2-.5)<.08);
  if (!faces.length && dark > .80) return null;
  // With tiny, scattered faces the scene reads as a group. Avoid isolating
  // background figures when nobody in the middle could anchor the crop.
  if (faces.length>=3 && largest<.05 && !faces.some(f=>Math.abs(f.x+f.w/2-.5)<.06) &&
      Math.max(...faces.map(f=>f.x))-Math.min(...faces.map(f=>f.x))>.5) return null;
  if (regions.length && !faces.length && regions.every(r=>r.w<.1) &&
      regions.some(r=>Math.abs(r.x+r.w/2-.5)<.055)) return null;
  const centroid=energy.reduce((sum,v,i)=>sum+v*(i+.5)/energy.length,0);
  let best = null;
  for (const width of [.41,.38,.35,.32,...(largest>.33?[.52]:faces.length>1?[.47]:[])]) {
    for (let step=0; step<=Math.round((1-width)*200); step++) {
      const left=step/200, right=left+width, mid=left+width/2;
      if (blocked.some(([l,r])=>left<r && right>l)) continue;
      let covered=0, interest=0;
      for (let j=0;j<energy.length;j++) {
        const distance=Math.abs((j+.5)/energy.length-mid);
        if (distance>width/2) continue;
        covered+=energy[j];
        interest+=energy[j]*(1-1.7*distance/width);
      }
      if (covered < .2 || (!faces.length && blocked.length && covered<.34 && (centroid<left || centroid>right))) continue;
      let score=interest*8+covered*2-6*(mid-.5)**2-12*Math.abs(.41-width);
      if (!faces.length && !blocked.length && subject.strength>.62) {
        score-=Math.min(1,Math.max(0,Math.abs(mid-subject.x)-.085)/.25)*subject.strength*3;
      }
      if (!faces.length) {
        let cut=0;
        for (let j=0;j<energy.length;j++){
          const x=(j+.5)/energy.length;
          if(Math.min(Math.abs(x-left),Math.abs(x-right))<.02)cut+=energy[j];
        }
        score-=Math.max(0,cut-.085)*3;
      }
      let primary=false, clipped=false;
      for (const f of faces) {
        const center=f.x+f.w/2, weight=1+f.w*6;
        const margin=Math.min(left===0?1:f.x-left,right>=.999?1:right-f.x-f.w);
        const importance=weight*(1.2-Math.abs(center-.5));
        if (margin>=0) {
          score+=importance*(1.6-2*Math.abs(center-mid)/width);
          score-=weight*Math.max(0,.055-margin)*21;
          if (f.w>=largest*.78 || Math.abs(center-.5)<.08) primary=true;
        } else if (f.x<right-.005 && f.x+f.w>left+.005) {
          score-=importance*2;
          if (f.w>=largest*.8 && f.w>.085) clipped=true;
        }
        if (nearCenter && Math.abs(center-.5)<.065 && margin<0) score-=2;
        if (faces.length===2 && f.w>=largest*.85 && margin<0) score-=3;
      }
      if ((faces.length && !primary) || clipped) continue;
      if (!best || best.score<score) best={left,width,focus:left*100/(1-width),score};
    }
  }
  return best;
}

function chooseBackdrop(candidates, preferred) {
  const first=candidates.find(c=>c.key===preferred);
  if (first?.crop) return first;
  // A safer alternate may be shared by both devices when the original
  // cannot be framed. Keep the fallback stable under enumeration changes.
  return candidates.filter(c=>c.crop).sort((a,b)=>
    Number(a.lettering)-Number(b.lettering) || b.crop.score-a.crop.score ||
    a.key.localeCompare(b.key))[0] ?? null;
}
// Require repeated detections or a strongly horizontal shape. Preserve
// nearby fragments, including short words at the start of a longer title.
function excludedRegions(all, {edge, match, words = [], block} = {}) {
  const wordsByShape = all.filter(r => r.w >= .06 && (
    (r.w >= .12 && r.w >= 2.4*r.h) ||
    all.some(t => t !== r && Math.abs(r.x+r.w/2-t.x-t.w/2)<.07 && Math.abs(t.y-r.y)<.1)
  ));
  const regions = all.filter(r => wordsByShape.includes(r) || wordsByShape.some(t =>
    Math.abs(r.y+r.h/2-t.y-t.h/2)<.055 && r.x<=t.x+t.w+.065 && t.x<=r.x+r.w+.065
  ));
  if (edge?.s > .52) {
    regions.push({...edge, pad:.04});
    if (match?.s > .7 && Math.abs(match.x-edge.x)<.1) regions.push({...match, pad:.04});
  }
  const span = block ? block[1]-block[0] : 0;
  const recognized = words.filter(w => w.t.length>3).length;
  if (recognized && span>.25 && (!regions.length || (recognized>=3 && span>.6))) {
    regions.push({x:block[0], w:span, pad:.02});
  }
  return regions;
}

module.exports={excludedRegions,textRegions,sceneProfile,planCrop,chooseBackdrop};

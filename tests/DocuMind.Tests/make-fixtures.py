"""Creates the sample documents in Fixtures with tools that are independent of DocuMind.
Needs: python-docx, openpyxl, python-pptx, Pillow, LibreOffice (doc/xls/ppt), rar and 7z.
All names and figures are fictional. usage: python make-fixtures.py (writes to ./Fixtures)"""
import os; os.makedirs("Fixtures",exist_ok=True); os.chdir("Fixtures")
import docx, openpyxl, pptx, io, os
from docx.shared import Pt, RGBColor, Cm
from docx.enum.text import WD_ALIGN_PARAGRAPH
from PIL import Image, ImageDraw, ImageFont
F='/usr/share/fonts/truetype/liberation/LiberationSans-Regular.ttf'
img=Image.new('RGB',(1100,420),'white'); d=ImageDraw.Draw(img); f=ImageFont.truetype(F,44)
d.text((40,40),"Toplantı Tutanağı",font=f,fill='black'); d.text((40,120),"Tarih: 15 Mart 2026",font=f,fill='black')
d.text((40,200),"Şirket bütçesi onaylandı.",font=f,fill='black'); d.text((40,280),"Ödeme günü değişmedi: ığüşöç İĞÜŞÖÇ",font=f,fill='black')
img.save('ocr-tr.png'); img.save('ocr-tr.jpg',quality=88); img.save('ocr-tr.webp')
chart=Image.new('RGB',(900,420),'#F3EFE4'); g=ImageDraw.Draw(chart); small=ImageFont.truetype(F,24)
for i,(q,v,c) in enumerate((('1. Çeyrek',120,'#2F6F8F'),('2. Çeyrek',145,'#2F6F8F'),('3. Çeyrek',161,'#F4CE4B'))):
    x=120+i*250; g.rectangle((x,340-v*1.6,x+150,340),fill=c); g.text((x+20,360),q,font=small,fill='#333')
    g.text((x+45,340-v*1.6-34),f'{v} bin',font=small,fill='#333')
chart.save('pic.png')
# DOCX
D=docx.Document(); s=D.sections[0]; s.header.paragraphs[0].text="Kuzey Yazılım – Dahili"; 
p=s.footer.paragraphs[0]; p.text="Sayfa "
from docx.oxml import OxmlElement; from docx.oxml.ns import qn
def fld(p,code):
    for t,v in (('begin',None),('instr',code),('separate',None),('text','1'),('end',None)):
        r=p.add_run()
        if t=='instr': e=OxmlElement('w:instrText'); e.set(qn('xml:space'),'preserve'); e.text=v
        elif t=='text': r.text=v; continue
        else: e=OxmlElement('w:fldChar'); e.set(qn('w:fldCharType'),t)
        r._r.append(e)
fld(p,' PAGE '); p.add_run(' / '); fld(p,' NUMPAGES ')
D.add_heading('Yıllık Faaliyet Raporu',0); D.add_heading('Giriş',1)
p=D.add_paragraph('Bu rapor, '); p.add_run('2026 yılı').bold=True; p.add_run(' çalışmalarını '); r=p.add_run('özetler'); r.italic=True; r.font.color.rgb=RGBColor(0xC0,0x39,0x2B); p.add_run('. Çığ, ığüşöç İĞÜŞÖÇ karakterleri doğru görünmelidir.')
p=D.add_paragraph('Ortalanmış altı çizili satır'); p.alignment=WD_ALIGN_PARAGRAPH.CENTER; p.runs[0].underline=True
for t in ('Yeni müşteri kazanımı','Süreç iyileştirme','Eğitim programı'): D.add_paragraph(t,style='List Bullet')
for t in ('Planla','Uygula','Ölç'): D.add_paragraph(t,style='List Number')
D.add_heading('Tablo',2); T=D.add_table(rows=1,cols=3); T.style='Table Grid'
for c,t in zip(T.rows[0].cells,('Çeyrek','Gelir (TL)','Gider (TL)')): c.text=t
for row in (('1. Çeyrek','120.000','80.500'),('2. Çeyrek','145.250','91.000'),('3. Çeyrek','160.900','99.750')):
    for c,t in zip(T.add_row().cells,row): c.text=t
D.add_paragraph(); D.add_picture('pic.png',width=Cm(11))
p=D.add_paragraph('Yılın üçüncü çeyreğinde gelir, yeni müşteri kazanımı sayesinde bir önceki çeyreğe göre belirgin biçimde arttı. Giderlerdeki yükseliş ise büyük ölçüde eğitim programı ve destek ekibinin genişlemesinden kaynaklandı. Süreç iyileştirme çalışmaları kapsamında teklif hazırlama süresi kısaltıldı, destek taleplerinin ilk yanıt süresi azaldı ve tekrarlanan işler için hazır şablonlar oluşturuldu. Önümüzdeki dönemde müşteri memnuniyetinin düzenli ölçülmesi, raporların aylık olarak paylaşılması ve ekiplerin ortak bir takvimle çalışması planlanıyor. Bütçenin yüzde onu beklenmeyen giderler için ayrıldı; kalan tutar ürün geliştirme ve tanıtım arasında paylaştırıldı.'); p.alignment=WD_ALIGN_PARAGRAPH.JUSTIFY
D.add_page_break(); D.add_heading('Sonuç',1); D.add_paragraph('Proje 31.12.2026 tarihinde tamamlandı. Toplam bütçe 426.150 TL oldu.')
D.save('rapor.docx')
# XLSX
W=openpyxl.Workbook(); w=W.active; w.title='Satışlar'
from openpyxl.styles import Font, PatternFill, Alignment
from openpyxl.chart import BarChart, Reference
import datetime
w.append(['Ürün','Adet','Birim Fiyat','Toplam','Tarih'])
for i,(a,b,c) in enumerate((('Defter',12,45.5),('Kalem',40,12.25),('Çanta',5,899.9)),2): w.append([a,b,c,f'=B{i}*C{i}',datetime.date(2026,3,i)])
w.append(['Genel toplam',None,None,'=SUM(D2:D4)'])
for c in w[1]: c.font=Font(bold=True,color='FFFFFF'); c.fill=PatternFill('solid',fgColor='1F4E79'); c.alignment=Alignment(horizontal='center')
for r in range(2,6):
    w[f'C{r}'].number_format='#,##0.00'; w[f'D{r}'].number_format='#,##0.00'; w[f'E{r}'].number_format='dd.mm.yyyy'
w.merge_cells('A5:C5'); w['A5'].alignment=Alignment(horizontal='right'); w.column_dimensions['A'].width=18; w.column_dimensions['E'].width=13; w.column_dimensions['D'].width=14
ch=BarChart(); ch.add_data(Reference(w,min_col=2,min_row=1,max_row=4),titles_from_data=True); w.add_chart(ch,'G2')
w.add_image(__import__('openpyxl.drawing.image',fromlist=['Image']).Image('pic.png'),'G20')
x=W.create_sheet('Notlar'); x['A1']='İkinci sayfa'; W.save('satis.xlsx')
# PPTX
from pptx.util import Inches, Pt as PPt; from pptx.enum.shapes import MSO_SHAPE; from pptx.dml.color import RGBColor as RC; from pptx.chart.data import CategoryChartData; from pptx.enum.chart import XL_CHART_TYPE
P=pptx.Presentation()
def paint(s,color):
    s.background.fill.solid(); s.background.fill.fore_color.rgb=RC.from_string(color)
s=P.slides.add_slide(P.slide_layouts[0]); paint(s,'1F3A4D'); s.shapes.title.text='Ürün Lansmanı'; s.placeholders[1].text='2026 ilkbahar planı'; s.notes_slide.notes_text_frame.text='Açılış konuşması 2 dakika.'
for ph,c in ((s.shapes.title,'FFFFFF'),(s.placeholders[1],'F4CE4B')): ph.text_frame.paragraphs[0].runs[0].font.color.rgb=RC.from_string(c)
s=P.slides.add_slide(P.slide_layouts[1]); s.shapes.title.text='Hedefler'; tf=s.placeholders[1].text_frame; tf.text='Yeni müşteri sayısını artır'
for t,l in (('Reklam bütçesi',1),('Destek süresini kısalt',0)): q=tf.add_paragraph(); q.text=t; q.level=l
s=P.slides.add_slide(P.slide_layouts[5]); s.shapes.title.text='Şekiller ve tablo'
b=s.shapes.add_shape(MSO_SHAPE.ROUNDED_RECTANGLE,Inches(.5),Inches(1.8),Inches(2.4),Inches(1.1)); b.text='Analiz'; b.fill.solid(); b.fill.fore_color.rgb=RC(0x2F,0x6F,0x8F)
s.shapes.add_shape(MSO_SHAPE.RIGHT_ARROW,Inches(3.05),Inches(2.05),Inches(.8),Inches(.6)); s.shapes.add_picture('pic.png',Inches(4),Inches(1.6),width=Inches(3))
t=s.shapes.add_table(3,3,Inches(.5),Inches(4.2),Inches(6.5),Inches(1.5)).table
for i,r in enumerate((('Ay','Hedef','Sonuç'),('Ocak','100','120'),('Şubat','110','105'))):
    for j,v in enumerate(r): t.cell(i,j).text=v
cd=CategoryChartData(); cd.categories=['A','B']; cd.add_series('S',(1,2)); s.shapes.add_chart(XL_CHART_TYPE.COLUMN_CLUSTERED,Inches(7.2),Inches(1.8),Inches(2.4),Inches(2.2),cd)
P.save('sunu.pptx')
open('liste.csv','w',encoding='cp1254',newline='').write('Ad;Kod;Tutar\r\nÇiğdem;00123;1250,75\r\n"Şen; Işık";00456;80\r\n')
open('notlar.md','w',encoding='utf-8').write('# Proje Notları\n\nBu **önemli** bir *belge* ve `kod` içerir. [Site](https://example.com)\n\n## Liste\n\n- Birinci\n- İkinci\n  - Alt madde\n\n1. Bir\n2. İki\n\n| Ad | Değer |\n|---|---|\n| Işık | 10 |\n\n> Alıntı satırı\n\n```\nvar x = 1;\n```\n')
open('sayfa.html','w',encoding='utf-8').write('<html><head><meta charset="utf-8"><style>h1{color:#234}</style><script>alert(1)</script></head><body><h1>Başlık İğne</h1><p>Paragraf <b>kalın</b> ve <a href="https://example.com">bağlantı</a>.</p><ul><li>Bir</li><li>İki</li></ul><table border=1><tr><th>A</th><th>B</th></tr><tr><td>1</td><td>2</td></tr></table></body></html>')

# Old formats and archives
import subprocess, zipfile
for src,to in (('rapor.docx','doc'),('satis.xlsx','xls'),('sunu.pptx','ppt')): subprocess.run(['soffice','--headless','--convert-to',to,src],check=True,stdout=subprocess.DEVNULL)
os.makedirs('alt',exist_ok=True); open('bilgi.txt','w',encoding='utf-8').write('arşiv içeriği: Işık\n'); open('alt/iç dosya.txt','w',encoding='utf-8').write('iç\n')
env={**os.environ,'LC_ALL':'C.UTF-8'}
for f in ('arsiv.rar','sifreli.rar','arsiv.zip','sifreli.zip'):
    if os.path.exists(f): os.remove(f)
subprocess.run(['rar','a','-idq','arsiv.rar','bilgi.txt','alt'],check=True,env=env); subprocess.run(['rar','a','-idq','-hpgizli','sifreli.rar','bilgi.txt'],check=True,env=env)
subprocess.run(['7z','a','-tzip','-pgizli','sifreli.zip','bilgi.txt'],check=True,stdout=subprocess.DEVNULL)
with zipfile.ZipFile('arsiv.zip','w',zipfile.ZIP_DEFLATED) as z: z.write('bilgi.txt'); z.write('alt/iç dosya.txt')
with zipfile.ZipFile('kotu.zip','w') as z: z.writestr('../../disari.txt','x'); z.writestr('normal.txt','y')
os.remove('bilgi.txt'); os.remove('alt/iç dosya.txt'); os.rmdir('alt')

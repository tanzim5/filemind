import os,tempfile,statistics,time,sys
sys.path.insert(0,os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
with tempfile.TemporaryDirectory() as root:
    os.environ["FILEMIND_DATA"]=root
    from app import db, main
    db.init()
    c=db.conn()
    for n in (10000,50000,100000):
        c.executemany("INSERT INTO files(id,root_id,path,name,kind,status,mtime,size) VALUES(?,1,?,?,'image','done',?,100)",
                      ((i,f"/test/{i}.jpg",f"{i}.jpg",i) for i in range(c.execute("SELECT COUNT(*) FROM files").fetchone()[0]+1,n+1)))
        c.commit()
        for off in (0,n-200):
            samples=[]
            for _ in range(6):
                start=time.perf_counter()
                page=main.files(media=True,limit=200,offset=off)
                samples.append((time.perf_counter()-start)*1000)
                assert page["total"]==n and [f["id"] for f in page["files"]]==list(range(n-off,n-off-200,-1))
            print(n,off,round(statistics.median(samples[1:]),2))
    c.close()
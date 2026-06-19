Add file caching to a sqlite database. 
On start, load in the whole database into memory.
Check if files exist before processing them, because the sqlite database might reference files that have been deleted 
(and that's fine. They should stay).
For now assume the files on disk won't change, they would just be added, not even deleted.
Add a command that does an import of all files.
The scan paths and pdf paths and whatnot now become fields in the database.
This will be executed in multiple tasks. Let's first discuss how this should be split into tasks based on the actual code from the project.

I'm planning to run an agent multiple times, executing the plan steps one by one, for better output.

We don't worry about unit of work and transactions right now.
Just assume all no 2 commands are going to be running simultaneously.
Having that work is a separate problem.

I suggest the following steps to necessarily be there:
1. Setting up sqlite (package in file system, nuget package), 
   configuring working access to it in the program, 
   adding a repository abstraction (ef core I guess).
   Put it in a separate project (ThesisReview.DataAccess.Abstractions and ThesisReview.DataAccess.Sqlite).
2. Designing the tables needed for this. 
   We're going to do a database-first approach.:
    - base paths: id, path, tag
    - documents: id, base path id, format
    - students: id, name-ru, name-ro
    - teachers: id, name-ru, name-ro, grad-stiintific
    - document relations: id_a, id_b  (don't duplicate the reverse map, just have 2 indices)
    - base path relations: id_a, id_b  (same)
    - file to thesis link: id_document, id_thesis
    - thesis: id, student_id, teacher_id, name-ru, name-ro
3. Adjust what ef core generates on scaffold.
   (So we're using the scaffold output directly, but adjust the t4 template it uses, you'll look up when planning this step).
   This is going to be done manually via a shell command.
4. Make queries for getting data from the db into the domain database abstraction used in the project (DocumentDb) 
   + the related lookups.
   We make tests for this functionality and ensure they cover everything.
   DocumentDb may be modified substantially, including its public APIs.
5. Handle import from file system to db.
   Separate functions callable as cli commands.
   Write tests for each of these (they follow as separate steps):
7. separate one for registering the thesis pdfs with the db,
9. separate one for parsing the thesis excel file and storing data from it in the database.
8. separate one for extracting student data + assigning unassigned thesis pdfs to students.
5. splitting pdfs and then registering the outputs.
6. separate one for classifying the split pages (using file paths from the db),
10. rerun specific tasks for specified documents by path, with validation that it's the right kind of file.
11. genereate ids for specific students on demand
12. handle student renames by adding a table (Prenume in the documents has a maiden name in the thesis list I think NumeVechi vs NumeNou)).
    in code this is done by implementing a NameRemapper that gets created from the data in the db.

A plan for each task should be output as a separete plan document.
The agent is going to be tasked to read one of these and pick it up.


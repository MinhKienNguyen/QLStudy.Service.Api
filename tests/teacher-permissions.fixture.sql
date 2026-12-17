-- Run only on an empty, disposable test database after backend initialization.
INSERT INTO "Semesters" ("Name", "IsActive", "CenterId")
VALUES ('__teacher_permissions_test__', true, 1),
       ('__teacher_permissions_other_semester__', false, 1);

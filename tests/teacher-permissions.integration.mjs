import assert from 'node:assert/strict';
import { randomUUID } from 'node:crypto';

// Run only against a disposable database with the two named semester fixtures below.
const baseUrl = process.argv[2] || 'http://127.0.0.1:18881';
let checks = 0;

async function request(method, path, body, token, expected = 200) {
  const response = await fetch(`${baseUrl}/api${path}`, {
    method,
    headers: {
      'Content-Type': 'application/json',
      ...(token ? { Authorization: `Bearer ${token}` } : {})
    },
    ...(body !== undefined ? { body: JSON.stringify(body) } : {})
  });
  assert.equal(response.status, expected, `${method} ${path}: expected ${expected}, got ${response.status}`);
  const text = await response.text();
  checks++;
  return text ? JSON.parse(text) : undefined;
}

const admin = await request('POST', '/auth/login', { email: 'admin@qlstudy.com', password: 'admin' });
const managerToken = admin.user.token;
const semesters = await request('GET', '/semesters', undefined, managerToken);
assert.deepEqual(semesters.map(s => s.name).sort(),
  ['__teacher_permissions_other_semester__', '__teacher_permissions_test__'],
  'Refusing to write outside the disposable test fixture.');
const primarySemester = semesters.find(s => s.name === '__teacher_permissions_test__');
const otherSemester = semesters.find(s => s.name === '__teacher_permissions_other_semester__');
const subjects = await request('GET', '/subjects', undefined, managerToken);
const allowedSubject = subjects[0].id;
const otherSubject = subjects[1].id;

async function createAccount(role, subjectIds = []) {
  const email = `${role.toLowerCase()}-${randomUUID()}@example.invalid`;
  const password = randomUUID();
  const account = await request('POST', '/users', {
    fullName: `Test ${role}`, email, password, role, status: 'Active', subjectIds
  }, managerToken, 201);
  const login = await request('POST', '/auth/login', { email, password });
  return { id: account.id, token: login.user.token, permissions: login.permissions };
}

const teacher = await createAccount('Teacher', [allowedSubject]);
const otherTeacher = await createAccount('Teacher', [allowedSubject, otherSubject]);
// A subject assignment alone must not grant access to another teacher's classes.
const unassignedTeacher = await createAccount('Teacher', [allowedSubject]);
const parent = await createAccount('Parent');
assert.deepEqual(Object.keys(teacher.permissions).filter(key => teacher.permissions[key]).sort(),
  ['attendance', 'penalties', 'students']);

async function createClass(name, subjectId, teacherId, semesterId = primarySemester.id) {
  return request('POST', '/classes', {
    name, semesterId, subjectId, teacherId,
    startDate: '2026-07-01', endDate: '2026-12-31', tuitionFee: 100
  }, managerToken, 201);
}
const allowedClass = await createClass('Allowed class', allowedSubject, teacher.id);
const otherClass = await createClass('Other subject class', otherSubject, otherTeacher.id);
const sameSubjectClass = await createClass('Same subject, other teacher', allowedSubject, otherTeacher.id);
const otherSemesterClass = await createClass('Assigned in other semester', allowedSubject, teacher.id, otherSemester.id);

async function createStudent(name, classIds) {
  return request('POST', '/students', {
    name, phoneNumber: '0900000000', email: 'student@example.invalid', classIds,
    classStartMonths: Object.fromEntries(classIds.map(id => [id, 'T7'])), startMonth: 'T7', rewardIds: []
  }, managerToken, 201);
}
const sharedStudent = await createStudent('Shared student', [allowedClass.id, otherClass.id, sameSubjectClass.id]);
const otherStudent = await createStudent('Other student', [otherClass.id]);
const sameSubjectStudent = await createStudent('Same subject, other teacher student', [sameSubjectClass.id]);
const otherSemesterStudent = await createStudent('Student in other semester', [otherSemesterClass.id]);
const before = await request('GET', `/students/${sharedStudent.id}`, undefined, managerToken);

// The same endpoint supplies class choices for Attendance and the Students filter.
const assignedClasses = await request('GET', `/classes?semesterId=${primarySemester.id}`, undefined, teacher.token);
assert.deepEqual(assignedClasses.map(c => c.id), [allowedClass.id]);
assert.equal((await request('GET', '/classes', undefined, teacher.token)).length, 2);
assert.deepEqual(await request('GET', '/classes', undefined, unassignedTeacher.token), []);
await request('GET', `/classes/${allowedClass.id}`, undefined, teacher.token);
await request('GET', `/classes/${sameSubjectClass.id}`, undefined, teacher.token, 403);
const adminClasses = await request('GET', `/classes?semesterId=${primarySemester.id}`, undefined, managerToken);
assert.deepEqual(adminClasses.map(c => c.id).sort((a, b) => a - b),
  [allowedClass.id, otherClass.id, sameSubjectClass.id].sort((a, b) => a - b));

const assignedStudents = await request('GET', `/students?semesterId=${primarySemester.id}`, undefined, teacher.token);
assert.deepEqual(assignedStudents.map(s => s.id), [sharedStudent.id]);
assert.deepEqual(assignedStudents[0].classIds, [allowedClass.id]);
assert.deepEqual(assignedStudents[0].classNames, [allowedClass.name]);
assert.deepEqual(Object.keys(assignedStudents[0].classStartMonths), [String(allowedClass.id)]);
assert.ok(assignedStudents[0].enrollments.every(e => e.classId === allowedClass.id));
const otherSemesterStudents = await request('GET', `/students?semesterId=${otherSemester.id}`, undefined, teacher.token);
assert.deepEqual(otherSemesterStudents.map(s => s.id), [otherSemesterStudent.id]);
assert.deepEqual(await request('GET', '/students', undefined, unassignedTeacher.token), []);
assert.deepEqual(await request('GET', `/students?classId=${sameSubjectClass.id}`, undefined, teacher.token), []);
assert.deepEqual(await request('GET', `/students?classId=${allowedClass.id}&semesterId=${otherSemester.id}`, undefined, teacher.token), []);
const filteredStudents = await request('GET', `/students?classId=${allowedClass.id}&semesterId=${primarySemester.id}`, undefined, teacher.token);
assert.deepEqual(filteredStudents.map(s => s.id), [sharedStudent.id]);
const teacherStudent = await request('GET', `/students/${sharedStudent.id}`, undefined, teacher.token);
assert.deepEqual(teacherStudent.classIds, [allowedClass.id]);
await request('GET', `/students/${sameSubjectStudent.id}`, undefined, teacher.token, 403);
const adminStudents = await request('GET', `/students?semesterId=${primarySemester.id}`, undefined, managerToken);
assert.deepEqual(adminStudents.map(s => s.id).sort((a, b) => a - b),
  [sharedStudent.id, otherStudent.id, sameSubjectStudent.id].sort((a, b) => a - b));
assert.deepEqual(before.classIds.sort((a, b) => a - b),
  [allowedClass.id, otherClass.id, sameSubjectClass.id].sort((a, b) => a - b));

// Editing contact details must not erase another teacher's class or enrollment history.
await request('PUT', `/students/${sharedStudent.id}`, {
  id: sharedStudent.id, name: 'Updated by teacher', phoneNumber: '0911111111', email: 'updated@example.invalid',
  classIds: [], classStartMonths: {}, classEnrollmentPlans: {}, rewardIds: [], startMonth: 'INVALID'
}, teacher.token, 204);
const after = await request('GET', `/students/${sharedStudent.id}`, undefined, managerToken);
assert.equal(after.name, 'Updated by teacher');
assert.equal(after.phoneNumber, '0911111111');
assert.equal(after.email, 'updated@example.invalid');
for (const key of ['classIds', 'classStartMonths', 'classStatuses', 'enrollments', 'rewardIds', 'startMonth'])
  assert.deepEqual(after[key], before[key], `${key} must be preserved`);

const updateBody = { id: otherStudent.id, name: 'Forbidden edit' };
await request('PUT', `/students/${otherStudent.id}`, updateBody, teacher.token, 403);
await request('PUT', `/students/${sameSubjectStudent.id}`, { id: sameSubjectStudent.id, name: 'Forbidden same-subject edit' }, teacher.token, 403);
await request('PUT', `/students/${otherStudent.id}`, updateBody, unassignedTeacher.token, 403);
await request('PUT', `/students/${otherStudent.id}`, updateBody, parent.token, 403);
await request('PUT', `/students/${sharedStudent.id}`, { id: sharedStudent.id, name: '  ' }, teacher.token, 400);
await request('POST', '/students', { name: 'Forbidden new student' }, teacher.token, 403);
await request('DELETE', `/students/${sharedStudent.id}`, undefined, teacher.token, 403);

const scoreBody = {
  studentId: sharedStudent.id, classId: allowedClass.id, date: '2026-10-03',
  testName: 'Teacher test', score: 8, maxScore: 10, note: ''
};
const score = await request('POST', '/studentscores', scoreBody, teacher.token);
await request('POST', '/studentscores', { ...scoreBody, classId: otherClass.id }, teacher.token, 403);
await request('POST', '/studentscores', { ...scoreBody, classId: sameSubjectClass.id }, teacher.token, 403);
await request('POST', '/studentscores', scoreBody, unassignedTeacher.token, 403);
await request('POST', '/studentscores', scoreBody, parent.token, 403);
await request('POST', '/studentscores', { ...scoreBody, studentId: otherStudent.id }, teacher.token, 400);
await request('POST', '/studentscores', { ...scoreBody, score: 11 }, teacher.token, 400);
await request('DELETE', `/studentscores/${score.id}`, undefined, teacher.token, 403);
await request('GET', `/studentscores?studentId=${sharedStudent.id}`, undefined, teacher.token);
await request('GET', `/studentscores?studentId=${otherStudent.id}`, undefined, teacher.token, 403);
await request('POST', '/studentscores', { ...scoreBody, classId: sameSubjectClass.id }, managerToken);
const teacherScores = await request('GET', `/studentscores?studentId=${sharedStudent.id}`, undefined, teacher.token);
assert.ok(teacherScores.every(s => s.classId === allowedClass.id));
assert.equal((await request('GET', `/studentscores?studentId=${sharedStudent.id}`, undefined, managerToken)).length, 2);

await request('GET', `/attendance?classId=${allowedClass.id}&date=2026-10-03`, undefined, teacher.token);
await request('GET', `/attendance?classId=${sameSubjectClass.id}&date=2026-10-03`, undefined, teacher.token, 403);
await request('GET', `/attendance/history?classId=${sameSubjectClass.id}`, undefined, teacher.token, 403);
await request('GET', `/attendance?classId=${sameSubjectClass.id}&date=2026-10-03`, undefined, managerToken);
await request('POST', `/attendance?classId=${allowedClass.id}&date=2026-10-03`,
  [{ studentId: sharedStudent.id, status: 'Present', note: '' }], teacher.token);
await request('POST', `/attendance?classId=${otherClass.id}&date=2026-10-03`, [], teacher.token, 403);
await request('POST', `/attendance?classId=${sameSubjectClass.id}&date=2026-10-03`, [], teacher.token, 403);
await request('POST', `/attendance?classId=${allowedClass.id}&date=2026-10-03`,
  [{ studentId: sameSubjectStudent.id, status: 'Present', note: '' }], teacher.token, 403);
await request('GET', `/attendance/history?classId=${allowedClass.id}`, undefined, teacher.token);
const rules = await request('GET', '/penalties/rules', undefined, teacher.token);
await request('POST', '/penalties', {
  studentId: sharedStudent.id, classId: allowedClass.id, penaltyRuleId: rules[0].id,
  date: '2026-10-03', amount: 5, note: 'Test penalty'
}, teacher.token);

await request('POST', '/rewardoptions', { name: 'Forbidden reward' }, teacher.token, 403);
await request('GET', '/users', undefined, teacher.token, 403);
await request('POST', '/subjects', { name: 'Forbidden subject' }, teacher.token, 403);
await request('PUT', '/users/permissions', [
  { role: 'Teacher', screenKey: 'tuition', isAllowed: true },
  { role: 'Teacher', screenKey: 'students', isAllowed: false }
], managerToken, 204);
const me = await request('GET', '/auth/me', undefined, teacher.token);
assert.equal(me.permissions.tuition, false);
assert.equal(me.permissions.students, true);

// Manager capabilities remain available.
await request('POST', '/studentscores', { ...scoreBody, classId: otherClass.id }, managerToken);
await request('DELETE', `/studentscores/${score.id}`, undefined, managerToken, 204);
await request('PUT', `/students/${otherStudent.id}`, {
  id: otherStudent.id, name: 'Updated by manager', classIds: [otherClass.id],
  classStartMonths: { [otherClass.id]: 'T7' }, startMonth: 'T7', rewardIds: []
}, managerToken, 204);
await request('DELETE', `/students/${otherStudent.id}`, undefined, managerToken, 204);

console.log(`PASS: ${checks} API requests; teacher menus, editing, scores, attendance, penalties, scope and manager access verified.`);
